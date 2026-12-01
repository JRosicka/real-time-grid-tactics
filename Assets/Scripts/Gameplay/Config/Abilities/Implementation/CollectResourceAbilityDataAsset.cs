using System;
using System.Collections.Generic;
using System.Linq;
using Audio;
using Gameplay.Entities;
using Gameplay.Entities.Abilities;
using Gameplay.Grid;
using Gameplay.Managers;
using UnityEngine;

namespace Gameplay.Config.Abilities {
    [CreateAssetMenu(menuName = "Abilities/CollectResourceAbilityData")]
    public class CollectResourceAbilityDataAsset : BaseAbilityDataAsset<CollectResourceAbilityData, CollectResourceAbilityParameters> { }

    /// <summary>
    /// A <see cref="AbilityDataBase{T}"/> configuration for a resource pickup being collected
    /// </summary>
    [Serializable]
    public class CollectResourceAbilityData : AbilityDataBase<CollectResourceAbilityParameters>, ITargetableAbilityData {
        public float BasePickupTime;
        public float LongPickupTime;
        
        public List<EntityData> CollectableResourceEntities;
        
        public override bool CancelableWhileOnCooldown => true;
        public override bool CancelableWhileInProgress => true;
        public override bool ManuallyCancelable => true;
        public override bool Targeted => true;
        
        private GridEntityCollection EntityCollection => GameManager.Instance.CommandManager.EntityCollection;

        public override void SelectAbility(GridEntity selector, object selectData) {
            GameManager.Instance.EntitySelectionManager.SelectTargetableAbility(this, selector.Team, null);
        }

        public override bool TryUseAbilityAutomatically(GridEntity selector, GridEntity targetEntity, GridEntity.TargetType targetType, Vector2Int targetCell) {
            if (targetType != GridEntity.TargetType.Neutral || !CollectableResourceEntities.Contains(targetEntity.EntityData)) {
                return false;
            }
            
            if (GameManager.Instance.AbilityAssignmentManager.StartPerformingAbility(selector, this, new CollectResourceAbilityParameters() {
                    Target = targetEntity, 
                }, true, true, true, true)) {
                GameAudio.Instance.AbilityTargetedSound(this);
            }
            return true;
        }

        protected override AbilityLegality AbilityLegalImpl(CollectResourceAbilityParameters parameters, GridEntity entity, GameTeam team, out string failureReason) {
            failureReason = null;
            return AbilityLegality.Legal;
        }

        public override AbilityLegality CanEntityUseAbility(GridEntity entity, GameTeam team, out string failureReason) {
            failureReason = null;
            return AbilityLegality.Legal;
        }

        protected override IAbility CreateAbilityImpl(CollectResourceAbilityParameters parameters, GridEntity performer, GameTeam? overrideTeam) {
            return new CollectResourceAbility(this, parameters, performer, overrideTeam);
        }

        public override IAbilityParameters DeserializeParametersFromJson(Dictionary<string, object> json) {
            return new CollectResourceAbilityParameters() {
                Target = GameManager.Instance.CommandManager.EntityCollection.GetEntityByID((long)json["Target"])
            };
        }

        public bool CanTargetCell(Vector2Int cellPosition, GridEntity selectedEntity, GameTeam selectorTeam, object targetData, out string whyNot) {
            whyNot = null;
            return GetCollectibleResourceAtLocation(cellPosition) != null;
        }
        public void DoTargetableAbility(Vector2Int cellPosition, GridEntity selectedEntity, GameTeam selectorTeam, object targetData) {
            GridEntity resourceToCollect = GetCollectibleResourceAtLocation(cellPosition);
            if (!resourceToCollect) return;
            
            GameManager.Instance.AbilityAssignmentManager.StartPerformingAbility(selectedEntity, this, new CollectResourceAbilityParameters {
                Target = resourceToCollect
            }, true, true, true, true);
        }
        public void RecalculateTargetableAbilitySelection(GridEntity selector, object targetData) {
            // Nothing to do
        }
        public void UpdateHoveredCell(GridEntity selector, Vector2Int? cell) {
            GameManager.Instance.GridIconDisplayer.DisplayOverHoveredCell(this, cell);
        }
        public void UpdateHoveredVertex(GridEntity selector, HashSet<Vector2Int> cellsAroundHoveredVertex) {
            // Nothing to do
        }
        
        public void OwnedPurchasablesChanged(GridEntity selector) {
            // Nothing to do
        }
        public void Deselect(GridEntity selector) {
            // Nothing to do
        }

        public bool MoveToTargetCellFirst => false;
        public GameObject CreateIconForTargetedCell(GameTeam selectorTeam, object targetData) {
            return null;
        }
        public string AbilityVerb => "collect";
        public bool ShowIconOnGridWhenSelected => true;
        public bool DeselectAfterAttempt => true;
        public List<MouseClick> DefaultAllowableClicks => new() { MouseClick.Left };

        private GridEntity GetCollectibleResourceAtLocation(Vector2Int cellPosition) {
            return EntityCollection.EntitiesAtLocation(cellPosition)?.Entities.Select(o => o.Entity)
                .FirstOrDefault(e => CollectableResourceEntities.Contains(e.EntityData));
        }
    }
}