using System;
using System.Collections.Generic;
using System.Linq;
using Gameplay.Entities;
using Gameplay.Entities.Abilities;
using UnityEngine;

namespace Gameplay.Config.Abilities {
    [CreateAssetMenu(menuName = "Abilities/SellStructureAbilityData")]
    public class SellStructureDataAsset : BaseAbilityDataAsset<SellStructureAbilityData, NullAbilityParameters> { }

    /// <summary>
    /// A <see cref="AbilityDataBase{T}"/> configuration for the selling a structure for a refund and a peasant
    /// </summary>
    [Serializable]
    public class SellStructureAbilityData : AbilityDataBase<NullAbilityParameters> {
        public EntityData Peasant;
        public float RefundProportion;
        
        private GridEntityCollection EntityCollection => GameManager.Instance.CommandManager.EntityCollection;
        
        public override bool CancelableWhileOnCooldown => true;
        public override bool CancelableWhileInProgress => false;
        public override bool ManuallyCancelable => false;

        public override void SelectAbility(GridEntity selector, object selectData) {
            GameManager.Instance.AbilityAssignmentManager.StartPerformingAbility(selector, this, new NullAbilityParameters(), true, false, false, true); 
        }

        public override bool TryUseAbilityAutomatically(GridEntity selector, GridEntity target, GridEntity.TargetType targetType, Vector2Int targetCell) {
            throw new NotImplementedException();
        }

        protected override AbilityLegality AbilityLegalImpl(NullAbilityParameters parameters, GridEntity entity, GameTeam team, out string failureReason) {
            failureReason = null;
            return AbilityLegality.Legal;
        }

        public override AbilityLegality CanEntityUseAbility(GridEntity entity, GameTeam team, out string failureReason) {
            failureReason = null;
            if (!entity.IsActive()) {
                return AbilityLegality.IndefinitelyIllegal;
            }

            // Not legal if the structure is producing anything
            if (entity.BuildQueue.Queue(team).Count > 0) {
                failureReason = "Can not sell while producing units.";
                return AbilityLegality.IndefinitelyIllegal;
            }
            
            // Not legal if the structure has any units on it
            if (OccupiedByOtherEntities(entity)) {
                failureReason = "Can not sell while occupied by units.";
                return AbilityLegality.IndefinitelyIllegal;
            }
            
            // Otherwise legal
            return AbilityLegality.Legal;
        }

        protected override IAbility CreateAbilityImpl(NullAbilityParameters parameters, GridEntity performer, GameTeam? overrideTeam) {
            return new SellStructureAbility(this, parameters, performer, overrideTeam);
        }

        public override IAbilityParameters DeserializeParametersFromJson(Dictionary<string, object> json) {
            return new NullAbilityParameters();
        }

        public bool OccupiedByOtherEntities(GridEntity performer) {
            if (performer.Location == null) return false;
            
            List<GridEntity> entitiesAtLocation = EntityCollection.EntitiesAtLocation(performer.Location.Value)?.Entities.Select(e => e.Entity).ToList();
            return entitiesAtLocation == null || entitiesAtLocation.Any(e => e != performer && !e.Tags.Contains(EntityTag.Resource));
        }
    }
}