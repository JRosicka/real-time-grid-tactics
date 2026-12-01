using System;
using System.Collections.Generic;
using Audio;
using Gameplay.Entities;
using Gameplay.Entities.Abilities;
using Gameplay.Grid;
using Gameplay.Managers;
using Gameplay.UI;
using UnityEngine;
using Util;

namespace Gameplay.Config.Abilities {
    [CreateAssetMenu(menuName = "Abilities/TargetAttackAbilityData")]
    public class TargetAttackAbilityDataAsset : BaseAbilityDataAsset<TargetAttackAbilityData, TargetAttackAbilityParameters> { }

    /// <summary>
    /// A <see cref="AbilityDataBase{T}"/> configuration for attacking a specific <see cref="GridEntity"/> and moving
    /// towards it if out of range
    /// </summary>
    [Serializable]
    public class TargetAttackAbilityData : AbilityDataBase<TargetAttackAbilityParameters>, ITargetableAbilityData, IAttackAbilityData {
        [SerializeField] private AttackAbilityLogicType _attackType;
        public AttackAbilityLogicType AttackType => _attackType;

        public override bool CancelableWhileOnCooldown => false;
        public override bool CancelableWhileInProgress => true;
        public override bool ManuallyCancelable => true;
        
        private TeamFogOfWarTracker TeamFogOfWarTracker => GameManager.Instance.FogOfWarManager!.GetLocalTeamTracker();

        public override void SelectAbility(GridEntity selector, object selectData) {
            GameManager.Instance.EntitySelectionManager.SelectTargetableAbility(this, selector.Team, null);
        }

        public override bool TryUseAbilityAutomatically(GridEntity selector, GridEntity target, GridEntity.TargetType targetType, Vector2Int targetCell) {
            if (targetType != GridEntity.TargetType.Attackable) {
                return false;
            }

            if (GameManager.Instance.AbilityAssignmentManager.StartPerformingAbility(selector, this, new TargetAttackAbilityParameters() {
                    Target = target, 
                    LastKnownLocation = targetCell
                }, true, true, true, true)) {
                GameAudio.Instance.AbilityTargetedSound(this);
                selector.SetTargetLocation(targetCell, target, PathVisualizer.PathType.TargetAttack);
            }
            return true;
        }

        protected override AbilityLegality AbilityLegalImpl(TargetAttackAbilityParameters parameters, GridEntity entity, GameTeam team, out string failureReason) {
            failureReason = null;
            return CanAttackTarget(parameters.Target, entity);
        }

        public override AbilityLegality CanEntityUseAbility(GridEntity entity, GameTeam team, out string failureReason) {
            failureReason = null;
            return AbilityLegality.Legal;
        }

        protected override IAbility CreateAbilityImpl(TargetAttackAbilityParameters parameters, GridEntity performer, GameTeam? overrideTeam) {
            return new TargetAttackAbility(this, parameters, performer, overrideTeam);
        }

        public override IAbilityParameters DeserializeParametersFromJson(Dictionary<string, object> json) {
            GridEntity target = GameManager.Instance.CommandManager.EntityCollection.GetEntityByID((long)json["Target"]);
            Vector2Int lastKnownLocation = json.TryGetValue("LastKnownLocation", out object location)
                ? ((string)location).ToVector2Int()
                : target.Location!.Value;
            return new TargetAttackAbilityParameters {
                Target = target,
                LastKnownLocation = lastKnownLocation,
            };
        }

        public bool CanTargetCell(Vector2Int cellPosition, GridEntity selectedEntity, GameTeam selectorTeam, System.Object targetData, out string whyNot) {
            whyNot = null;
            GridEntity target = GameManager.Instance.GetTopEntityAtLocation(cellPosition);
            AbilityLegality legality = CanAttackTarget(target, selectedEntity);
            return legality == AbilityLegality.Legal;
        }

        private AbilityLegality CanAttackTarget(GridEntity target, GridEntity selector) {
            if (selector == null) return AbilityLegality.IndefinitelyIllegal;
            if (target == null) return AbilityLegality.IndefinitelyIllegal;    // Need a target to target-fire
            if (target.Team == selector.Team) return AbilityLegality.IndefinitelyIllegal;  // Can only target enemies
            if (target.Team == GameTeam.Neutral && !target.EntityData.Attackable) return AbilityLegality.IndefinitelyIllegal;  // Can not target friendly neutrals
            if (target.Location == null || (TeamFogOfWarTracker?.IsLocationHidden(target.Location.Value) ?? false)) return AbilityLegality.IndefinitelyIllegal; // Can not target entities in hidden cells
            return AbilityLegality.Legal;
        }

        public void DoTargetableAbility(Vector2Int cellPosition, GridEntity selectedEntity, GameTeam selectorTeam, System.Object targetData) {
            GridEntity target = GameManager.Instance.GetTopEntityAtLocation(cellPosition);    // Only able to target the top entity!
            if (target != null && (target.Team == selectedEntity.Team || (target.Team == GameTeam.Neutral && !target.EntityData.Attackable))) {
                Debug.LogWarning("No eligible target!");
                return;
            }
            GameManager.Instance.AbilityAssignmentManager.StartPerformingAbility(selectedEntity, this, new TargetAttackAbilityParameters {
                Target = target,
                LastKnownLocation = cellPosition
            }, true, true, true, true);
            selectedEntity.SetTargetLocation(cellPosition, target, PathVisualizer.PathType.TargetAttack);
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
        
        public string AbilityVerb => "target-attack";
        public bool ShowIconOnGridWhenSelected => true;
        public bool DeselectAfterAttempt => true;
        public List<MouseClick> DefaultAllowableClicks => new() { MouseClick.Left };
    }
}