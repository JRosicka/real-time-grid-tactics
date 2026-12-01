using System;
using Gameplay.Config;
using Gameplay.Config.Upgrades;
using Gameplay.Entities;
using Gameplay.Entities.Abilities;
using Gameplay.Entities.Upgrades;
using Gameplay.Managers;
using JetBrains.Annotations;
using Mirror;
using UnityEngine;
using Util;

/// <summary>
/// Interface through which to do any game-related actions, like moving a unit, spawning a unit, using an ability, etc.
/// In multiplayer games, these commands are networked to the server.
/// </summary>
public interface ICommandManager {
    void Initialize(Transform spawnBucketPrefab, GameManager gameManager, AbilityAssignmentManager abilityAssignmentManager);
    void SpawnEntity(EntityData data, Vector2Int spawnLocation, GameTeam team, GridEntity spawnerEntity, Vector2Int spawnerLocation, bool built, bool playSpawnAnimation, bool allowRally);
    /// <summary>
    /// Stop keeping track of an entity and also destroy it.
    /// Waits for one update cycle before doing so, so that any commands that the entity is executing in the execution
    /// cycle can be performed.
    /// </summary>
    void UnRegisterEntity(GridEntity entity, bool showDeathAnimation, bool selectFriendlyEntityAtLocation);
    void DestroyEntity(GridEntity entity);
    void MoveEntityToCell(GridEntity entity, Vector2Int destination);
    public void RemoveEntityFromGrid(GridEntity entity);
    public void PutEntityBackOnGrid(GridEntity entity, Vector2Int destination);
    GridEntityCollection.PositionedGridEntityCollection GetEntitiesAtCell(Vector2Int location);
    /// <summary>
    /// Tell the server to start the process of performing an ability. Triggers an execution of active abilities in <see cref="AbilityExecutor"/>
    /// </summary>
    void StartPerformingAbility(IAbility ability, bool fromInput);
    void AbilityEffectPerformed(IAbility ability);
    void AbilityFailed(IAbility ability);
    void UpdateInProgressAbilities([CanBeNull] GridEntity entity);
    void QueueAbility(IAbility ability, IAbility abilityToDependOn);
    void MarkAbilityTimerExpired(IAbility ability);
    void UpdateUpgradeStatus(UpgradeData data, [CanBeNull] GridEntity performer, GameTeam team, UpgradeStatus newStatus);
    void MarkUpgradeTimerExpired(UpgradeData upgradeData, GameTeam team);
    bool AbilityAlreadyCanceled(IAbility ability);
    void CancelAbility(IAbility ability, bool recordForReplay);
    void UpdateNetworkableField(NetworkBehaviour parent, string fieldName, INetworkableFieldValue newValue, string metaData);
    /// <summary>
    /// An entity was just registered (spawned). Triggered on server. 
    /// </summary>
    event Action<GameTeam> EntityRegisteredEvent;
    /// <summary>
    /// An entity was just unregistered (killed). Triggered on server. 
    /// </summary>
    event Action<GameTeam> EntityUnregisteredEvent;
    /// <summary>
    /// Client-side event that the entity collection has generally been updated during a collection sync.
    /// </summary>
    event Action EntityCollectionChangedEvent;
    /// <summary>
    /// Client-side event for a single entity getting updated in the collection, with the update info
    /// </summary>
    event EntityUpdatedDelegate EntityUpdatedEvent;
    GridEntityCollection EntityCollection { get; }
    Transform SpawnBucket { get; }
    AbilityExecutor AbilityExecutor { get; }
}