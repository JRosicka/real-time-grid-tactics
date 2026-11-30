using Gameplay.Config;
using Gameplay.Config.Upgrades;
using Gameplay.Entities;
using Gameplay.Entities.Abilities;
using Gameplay.Entities.Upgrades;
using Gameplay.Managers;
using JetBrains.Annotations;
using Mirror;
using UnityEngine;

public class SPCommandManager : AbstractCommandManager {
    public override void Initialize(Transform spawnBucketPrefab, GameManager gameManager, AbilityAssignmentManager abilityAssignmentManager) {
        SpawnBucket = Instantiate(spawnBucketPrefab, gameManager.transform);
        AbilityExecutor.Initialize(this, gameManager.GameEndManager, abilityAssignmentManager, true);
    }

    public override void SpawnEntity(EntityData data, Vector2Int spawnLocation, GameTeam team, GridEntity spawnerEntity, Vector2Int spawnerLocation, bool built, bool playSpawnAnimation, bool allowRally) {
        DoSpawnEntity(data, spawnLocation, entityUID => {
            GridEntity entityInstance = Instantiate(GridEntityPrefab, GridController.GetWorldPosition(spawnLocation),
                Quaternion.identity, SpawnBucket);

            entityInstance.ServerInitialize(data, team, spawnLocation, entityUID);
            entityInstance.ClientInitialize(data, team, built, entityUID, spawnerLocation, playSpawnAnimation);

            return entityInstance;
        }, team, spawnerEntity, spawnerLocation, allowRally);
    }

    protected override void RegisterEntity(GridEntity entity, EntityData data, Vector2Int position, GridEntity entityToIgnore) {
        DoRegisterEntity(entity, data, position, entityToIgnore);
    }

    public override void UnRegisterEntity(GridEntity entity, bool showDeathAnimation, bool selectFriendlyEntityAtLocation) {
        DoMarkEntityUnregistered(entity, showDeathAnimation, selectFriendlyEntityAtLocation);
        DoUnRegisterEntity(entity);
    }

    public override void DestroyEntity(GridEntity entity) {
        // Might have already been destroyed if transitioning between preview replays
        if (entity) {
            Destroy(entity.gameObject);
        }
    }

    public override void StartPerformingAbility(IAbility ability, bool fromInput) {
        DoStartPerformingAbility(ability, fromInput);
    }

    public override void AbilityEffectPerformed(IAbility ability) {
        DoAbilityEffectPerformed(ability);
    }
    public override void AbilityFailed(IAbility ability) {
        DoAbilityFailed(ability);
        UpdateClientForAbilityFailed(ability);
    }

    public override void UpdateInProgressAbilities(GridEntity entity) {
        if (entity == null) return;
        DoUpdateInProgressAbilities(entity, entity.InProgressAbilities);
    }

    public override void QueueAbility(IAbility ability, IAbility abilityToDependOn) {
        DoQueueAbility(ability, abilityToDependOn);
    }
    
    public override void MarkAbilityTimerExpired(IAbility ability) {
        DoMarkAbilityTimerExpired(ability, false);
    }

    protected override void SendCollectionUpdateEvent(GridEntity entity, GridEntityCollectionUpdate updateType, Vector2Int previousLocation, Vector2Int newLocation) {
        DoSendEntityUpdateEvent(entity, updateType, previousLocation, newLocation);
    }

    public override void UpdateUpgradeStatus(UpgradeData data, [CanBeNull] GridEntity performer, GameTeam team, UpgradeStatus newStatus) {
        DoUpdateUpgradeStatus(data, team, newStatus);
        DoMarkUpgradeStatusUpdated(data, performer, team, newStatus);
    }

    public override void MarkUpgradeTimerExpired(UpgradeData upgradeData, GameTeam team) {
        DoMarkUpgradeTimerExpired(upgradeData, team);
    }

    public override void CancelAbility(IAbility ability, bool recordForReplay) {
        bool success = DoCancelAbility(ability, recordForReplay);
        if (success) {
            DoMarkAbilityTimerExpired(ability, true);
        }
    }

    public override void UpdateNetworkableField(NetworkBehaviour parent, string fieldName, INetworkableFieldValue newValue, string metadata) {
        DoUpdateNetworkableField(parent, fieldName, newValue, metadata);
    }
}