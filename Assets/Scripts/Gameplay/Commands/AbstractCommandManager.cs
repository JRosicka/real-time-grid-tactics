using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Gameplay.Config;
using Gameplay.Config.Abilities;
using Gameplay.Config.Upgrades;
using Gameplay.Entities;
using Gameplay.Entities.Abilities;
using Gameplay.Entities.Upgrades;
using Gameplay.Grid;
using Gameplay.Managers;
using JetBrains.Annotations;
using Mirror;
using Scenes;
using Sirenix.Utilities;
using UnityEngine;
using Util;

/// <summary>
/// Interface through which to do any game-related actions, like moving a unit, spawning a unit, using an ability, etc.
/// In multiplayer games, these commands are networked to the server.
///
/// Also keeps a collection of all the currently active <see cref="GridEntity"/>s and their locations on the grid. 
/// </summary>
public abstract class AbstractCommandManager : NetworkBehaviour, ICommandManager {
    [field:SyncVar]
    public Transform SpawnBucket { get; protected set; }
    [SerializeField] private AbilityExecutor _abilityExecutor;
    public AbilityExecutor AbilityExecutor => _abilityExecutor;
    private readonly IDGenerator _entityIDGenerator = new IDGenerator();

    public GridEntity GridEntityPrefab;
    
    // Server only
    private readonly List<string> _canceledAbilities = new List<string>();
    // Server only
    public bool AbilityAlreadyCanceled(IAbility ability) => _canceledAbilities.Contains(ability.UID);

    protected GridController GridController => GameManager.Instance.GridController;
    private AbilityAssignmentManager AbilityAssignmentManager => GameManager.Instance.AbilityAssignmentManager;
    
    private readonly GridEntityCollection _entityCollection = new GridEntityCollection();

    public abstract void UpdateUpgradeStatus(UpgradeData data, [CanBeNull] GridEntity performer, GameTeam team, UpgradeStatus newStatus);
    public abstract void MarkUpgradeTimerExpired(UpgradeData upgradeData, GameTeam team);
    public abstract void CancelAbility(IAbility ability, bool recordForReplay);
    public abstract void UpdateNetworkableField(NetworkBehaviour parent, string fieldName, INetworkableFieldValue newValue, string metadata);

    /// <summary>
    /// An entity was just registered (spawned). Triggered on server. 
    /// </summary>
    public event Action<GameTeam> EntityRegisteredEvent;
    /// <summary>
    /// An entity was just unregistered (killed). Triggered on server. 
    /// </summary>
    public event Action<GameTeam> EntityUnregisteredEvent;
    /// <summary>
    /// Client-side event that the entity collection has generally been updated during a collection sync. 
    /// </summary>
    public event Action EntityCollectionChangedEvent;
    /// <summary>
    /// Client-side event for a single entity getting updated in the collection, with the update info
    /// </summary>
    public event EntityUpdatedDelegate EntityUpdatedEvent;

    public GridEntityCollection EntityCollection => _entityCollection;

    public abstract void Initialize(Transform spawnBucketPrefab, GameManager gameManager, AbilityAssignmentManager abilityAssignmentManager);
    
    /// <summary>
    /// Attempts to spawn a new instance of the provided <see cref="GridEntity"/> at the specified location on the game
    /// grid. No-op if another entity already exists in the specified location. 
    /// </summary>
    public abstract void SpawnEntity(EntityData data, Vector2Int spawnLocation, GameTeam team, GridEntity spawnerEntity, Vector2Int spawnerLocation, bool built, bool playSpawnAnimation, bool allowRally);

    // TODO need to have some way of verifying that these commands are legal for the client to do - especially doing stuff with GridEntites, we gotta own em
    // Maybe we can just make these abstract methods virtual, include a check at the beginning, and then have the overrides call base() at the start
    /// <summary>
    /// Register a new <see cref="GridEntity"/> into the <see cref="GridEntityCollection"/> so that we can keep track of it.
    /// We need to pass both the entity and its data separately because the entity might not have bee initialized with its data yet. 
    /// </summary>
    protected abstract void RegisterEntity(GridEntity entity, EntityData data, Vector2Int position, GridEntity entityToIgnore);
    
    public abstract void UnRegisterEntity(GridEntity entity, bool showDeathAnimation, bool selectFriendlyEntityAtLocation);
    public abstract void DestroyEntity(GridEntity entity);

    public void MoveEntityToCell(GridEntity entity, Vector2Int destination) {
        Vector2Int previousLocation = entity.Location!.Value;
        _entityCollection.MoveEntity(entity, destination);
        // We need to update the entity location first so that EntityCollectionChanged listeners get the updated value for the entity location
        entity.UpdateEntityLocation(destination);
        SyncEntityCollection(entity, GridEntityCollectionUpdate.Move, previousLocation, destination);
        // Now that the entity collection is synced, we can let listeners know that the entity moved 
        entity.TriggerEntityMovedEvent();
    }

    public void RemoveEntityFromGrid(GridEntity entity) {
        entity.BuildQueue.CancelAllBuilds(GameTeam.Player1);
        entity.BuildQueue.CancelAllBuilds(GameTeam.Player2);
        GameManager.Instance.AbilityAssignmentManager.CancelAllAbilities(entity, false);
        
        Vector2Int previousLocation = entity.Location!.Value;
        _entityCollection.RemoveEntityFromGrid(entity, true);
        // We need to update the entity location first so that EntityCollectionChanged listeners get the updated value for the entity location
        entity.UpdateEntityLocation(null);
        SyncEntityCollection(entity, GridEntityCollectionUpdate.RemoveFromGrid, previousLocation, default);
        entity.SetCarriedStatus(true);
        // Now that the entity collection is synced, we can let listeners know that the entity was removed 
        entity.TriggerEntityMovedEvent();
    }

    public void PutEntityBackOnGrid(GridEntity entity, Vector2Int destination) {
        _entityCollection.PutEntityBackOnGrid(entity, destination);
        // We need to update the entity location first so that EntityCollectionChanged listeners get the updated value for the entity location
        entity.UpdateEntityLocation(destination);
        SyncEntityCollection(entity, GridEntityCollectionUpdate.PutBackOnGrid, default, destination);
        entity.SetCarriedStatus(false);
        // Now that the entity collection is synced, we can let listeners know that the entity was added 
        entity.TriggerEntityMovedEvent();
        
        // TODO trigger on start abilities?
    }
    
    public GridEntityCollection.PositionedGridEntityCollection GetEntitiesAtCell(Vector2Int location) {
        return _entityCollection.EntitiesAtLocation(location);
    }

    public abstract void StartPerformingAbility(IAbility ability, bool fromInput);
    public abstract void AbilityEffectPerformed(IAbility ability);
    public abstract void AbilityFailed(IAbility ability);
    public abstract void UpdateInProgressAbilities(GridEntity entity);
    public abstract void QueueAbility(IAbility ability, IAbility abilityToDependOn);
    public abstract void MarkAbilityTimerExpired(IAbility ability);

    protected abstract void SendCollectionUpdateEvent(GridEntity entity, GridEntityCollectionUpdate updateType, Vector2Int previousLocation, Vector2Int newLocation);

    protected void DoSpawnEntity(EntityData data, Vector2Int spawnLocation, Func<long, GridEntity> spawnFunc, GameTeam team, GridEntity spawnerEntity, Vector2Int spawnerLocation, bool allowRally) {
        List<GridEntity> entitiesToIgnore = spawnerEntity != null ? new List<GridEntity> {spawnerEntity} : null;
        if (!PathfinderService.CanEntityEnterCell(spawnLocation, data, team, entitiesToIgnore)) {
            return;
        }

        long entityUID = _entityIDGenerator.GenerateUID();
        GridEntity entityInstance = spawnFunc(entityUID);
        RegisterEntity(entityInstance, data, spawnLocation, spawnerEntity);

        if (spawnerLocation != spawnLocation) {
            // Add movement cooldown
            GameplayTile tile = GameManager.Instance.GridController.GridData.GetCell(spawnLocation)!.Tile;
            GameManager.Instance.AbilityAssignmentManager.AddMovementTime(entityInstance, entityInstance.MoveTimeToTile(tile));
        }
        
        // Apply any active upgrades to the new entity
        IGamePlayer player = GameManager.Instance.GetPlayerForTeam(team);
        player?.OwnedPurchasablesController.Upgrades.ApplyUpgrades(entityInstance);

        // Handle rally ability
        if (allowRally && spawnerEntity != null && spawnerEntity.TargetLocationLogicValue.CanRally && spawnerEntity.TargetLocationLogicValue.CurrentTarget != spawnerLocation) {
            RallyAbilityData rallyAbilityData = spawnerEntity.GetAbilityData<RallyAbilityData>();
            if (rallyAbilityData != null) {
                CollectResourceAbilityData collectAbilityData =
                    entityInstance.GetAbilityData<CollectResourceAbilityData>();
                GridEntity target =
                    GameManager.Instance.GetTopEntityAtLocation(spawnerEntity.TargetLocationLogicValue.CurrentTarget);
                if (collectAbilityData != null &&
                    collectAbilityData.CollectableResourceEntities.Contains(target?.EntityData)) {
                    // Collect the entity
                    GameManager.Instance.AbilityAssignmentManager.StartPerformingAbility(entityInstance,
                        collectAbilityData, new CollectResourceAbilityParameters {
                            Target = target
                        }, false, true, true, true);
                } else if (!data.CanAttack) {
                    // Move command
                    entityInstance.TryMoveToCell(spawnerEntity.TargetLocationLogicValue.CurrentTarget, false, false, false);
                } else if (rallyAbilityData.RallyingUnitsCanTargetAttack && spawnerEntity.TargetLocationLogicValue.TargetEntity) {
                    // Target-attack the target entity
                    entityInstance.TryAttack(spawnerEntity.TargetLocationLogicValue.CurrentTarget, spawnerEntity.TargetLocationLogicValue.TargetEntity);
                } else if (rallyAbilityData.RallyingUnitsAreAttackers) {
                    // Attack-move
                    entityInstance.TryAttack(spawnerEntity.TargetLocationLogicValue.CurrentTarget, null);
                } else {
                    // Move command
                    entityInstance.TryMoveToCell(spawnerEntity.TargetLocationLogicValue.CurrentTarget, false, false, false);
                }
            }
        }
        
        // Now that the entity is registered, perform any on-start abilities
        if (GameManager.Instance.GameSetupManager.GameRunning) {
            AbilityAssignmentManager.PerformOnStartAbilitiesForEntity(entityInstance);
        }
    }
    
    protected void DoRegisterEntity(GridEntity entity, EntityData data, Vector2Int position, GridEntity entityToIgnore) {
        if (entity.Registered)
            return;
        
        _entityCollection.RegisterEntity(entity, position, data.GetStackOrder(), entityToIgnore);
        entity.Registered = true;
        SyncEntityCollection(entity, GridEntityCollectionUpdate.Register, default, position);
        EntityRegisteredEvent?.Invoke(entity.Team);
    }

    protected void DoUnRegisterEntity(GridEntity entity) {
        Vector2Int? location = entity.Location;
        entity.BuildQueue.CancelAllBuilds(GameTeam.Player1);
        entity.BuildQueue.CancelAllBuilds(GameTeam.Player2);
        GameManager.Instance.AbilityAssignmentManager.CancelAllAbilities(entity, false);
        _entityCollection.UnRegisterEntity(entity);
        SyncEntityCollection(entity, GridEntityCollectionUpdate.Unregister, location ?? default, default);
        EntityUnregisteredEvent?.Invoke(entity.Team);
    }

    protected void DoMarkEntityUnregistered(GridEntity entity, bool showDeathAnimation, bool selectFriendlyEntityAtLocation) {
        entity.OnUnregistered(showDeathAnimation, selectFriendlyEntityAtLocation);
    }
    
    protected void DoStartPerformingAbility(IAbility ability, bool fromInput) {
        // Don't do anything if the performer has been killed 
        if (!ability.Performer.IsActive()) return;

        if (fromInput && ability.AbilityData.TryingToPerformCancelsHoldPosition) {
            ability.Performer.ToggleHoldPosition(false, false);
        }
        
        // Assign a UID here since this is guaranteed to be on the server (if MP)
        if (ability.UID == null) {
            string abilityType = ability.AbilityData.ContentResourceID;
            ability.UID = $"{ability.Performer.UID}_{abilityType}_{ability.Performer.AbilityInstanceCount[abilityType]++}";
        }

        bool success = ability.TryDoAbilityStartEffect();
        if (!success) {
            Debug.LogWarning($"Tried to pay the cost up front while performing the ability {ability.AbilityData.AbilitySlotInfo.ID}, but we are not able to pay the cost.");
            return;
        }

        ability.Performer.InProgressAbilities.Add(ability);
        if (fromInput) {
            AbilityExecutor.MarkInProgressAbilitiesDirty(ability.Performer);
            AbilityExecutor.ExecuteAbilities(true);
        } else {
            // We need to update the abilities list now since we did not just execute an abilities loop, where it would have gotten updated
            UpdateInProgressAbilities(ability.Performer);
        }
    }
    
    protected void DoUpdateInProgressAbilities(GridEntity performer, List<IAbility> updatedAbilitySet) {
        performer.UpdateInProgressAbilities(updatedAbilitySet);
    }
    
    protected void DoAbilityEffectPerformed(IAbility ability) {
        ability.Performer.AbilityPerformed(ability);
    }

    protected void DoMarkAbilityTimerExpired(IAbility ability, bool canceled) {
        // Check to make sure that the entity performing the ability is still around
        if (ability.Performer != null) {
            AbilityAssignmentManager.ExpireTimerForAbility(ability.Performer, ability, canceled);
        } 
    }

    protected void DoUpdateUpgradeStatus(UpgradeData data, GameTeam team, UpgradeStatus newStatus) {
        IUpgrade upgrade = GameManager.Instance.GetPlayerForTeam(team).OwnedPurchasablesController.Upgrades.GetUpgrade(data);
        switch (newStatus) {
            case UpgradeStatus.NeitherOwnedNorInProgress:
                // Canceled
                upgrade.RemoveUpgrade();
                break;
            case UpgradeStatus.InProgress:
                // Nothing to do here on the server
                break;
            case UpgradeStatus.Owned:
                // Completed
                upgrade.UpgradeFinished();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(newStatus), newStatus, null);
        }
    }
    
    protected void DoMarkUpgradeStatusUpdated(UpgradeData data, [CanBeNull] GridEntity performer, GameTeam team, UpgradeStatus newStatus) {
        GameManager.Instance.GetPlayerForTeam(team).OwnedPurchasablesController.UpdateUpgradeStatus(data, performer, team, newStatus);
    }

    protected void DoMarkUpgradeTimerExpired(UpgradeData upgradeData, GameTeam team) {
        GameManager.Instance.GetPlayerForTeam(team).OwnedPurchasablesController.ExpireUpgradeTimer(upgradeData);
    }

    protected void DoQueueAbility(IAbility ability, IAbility abilityToDependOn) {
        IAbility abilityInstance = abilityToDependOn.Performer.InProgressAbilities.FirstOrDefault(a => a.UID == abilityToDependOn.UID);
        if (abilityInstance == null) {
            Debug.LogWarning("Unable to find ability instance when queueing ability");
            return;
        }
        ability.QueuedAfterAbilityID = abilityInstance.UID;
        ability.Performer.QueuedAbilities.Add(ability);
    }

    /// <summary>
    /// Try to cancel the given ability
    /// </summary>
    /// <returns>True if successfully canceled, otherwise false if can't be canceled or already canceled</returns>
    protected bool DoCancelAbility(IAbility ability, bool recordForReplay) {
        if (!ability.AbilityData.CanBeCanceled) return false;
        if (AbilityAlreadyCanceled(ability)) return false;

        _canceledAbilities.Add(ability.UID);
        AbilityAssignmentManager.CancelAbility(ability.Performer, ability, recordForReplay);
        return true;
    }

    // Server method
    protected void DoAbilityFailed(IAbility ability) {
        ability.Fail();
    }
    
    // Client method
    protected void UpdateClientForAbilityFailed(IAbility ability) {
        ability.Performer.AbilityFailed(ability.AbilityData);
    }

    protected void DoUpdateNetworkableField(NetworkBehaviour parent, string fieldName, INetworkableFieldValue newValue, string metadata) {
        if (parent == null) {
            // The parent (GridEntity or otherwise) has been destroyed. Just do nothing. 
            Debug.Log($"Parent is kill for {fieldName}");
            return;
        }
        Type type = parent.GetType();
        BindingFlags bindingFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        MemberInfo info = type.GetField(fieldName, bindingFlags) as MemberInfo 
                          ?? type.GetProperty(fieldName, bindingFlags); 
        NetworkableField networkableField = (NetworkableField)info.GetMemberValue(parent);
        networkableField.DoUpdateValue(newValue, metadata);
    }

    protected void DoSendEntityUpdateEvent(GridEntity entity, GridEntityCollectionUpdate updateType, Vector2Int previousLocation, Vector2Int newLocation) {
        if (!NetworkServer.active && NetworkClient.active) {
            // MP but not server, so the entity collection needs updating
            _entityCollection.ApplyEntityUpdate(entity, updateType, previousLocation, newLocation);
        }
        EntityCollectionChangedEvent?.Invoke();
        EntityUpdatedEvent?.Invoke(entity, updateType, previousLocation, newLocation);
    }
    
    /// <summary>
    /// Reset the reference for <see cref="_entityCollection"/> to force a sync across clients. Just updating fields in the class
    /// is not enough to get the sync to occur. 
    /// </summary>
    private void SyncEntityCollection(GridEntity entity, GridEntityCollectionUpdate updateType, Vector2Int previousLocation, Vector2Int newLocation) {
        LogTimestamp(nameof(SyncEntityCollection));
        SendCollectionUpdateEvent(entity, updateType, previousLocation, newLocation);
    }
    
    [System.Diagnostics.Conditional("AF_LATENCY_TESTING")]
    protected void LogTimestamp(string trigger) {
        Debug.Log($"Timestamp for ({trigger}): {DateTime.Now:h:mm:ss.fff}");
    }
}