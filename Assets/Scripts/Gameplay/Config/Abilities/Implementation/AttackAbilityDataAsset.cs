using System;
using System.Collections.Generic;
using Gameplay.Entities;
using Gameplay.Entities.Abilities;
using Gameplay.Grid;
using Gameplay.UI;
using UnityEngine;
using Util;

namespace Gameplay.Config.Abilities {
    [CreateAssetMenu(menuName = "Abilities/AttackAbilityData")]
    public class AttackAbilityDataAsset : BaseAbilityDataAsset<AttackAbilityData, AttackAbilityParameters> { }

    /// <summary>
    /// A <see cref="AbilityDataBase{T}"/> configuration for doing an attack move (moving towards a target cell and
    /// attacking anything on the way)
    /// </summary>
    [Serializable]
    public class AttackAbilityData : AbilityDataBase<AttackAbilityParameters>, ITargetableAbilityData, IAttackAbilityData {
        [SerializeField] private AttackAbilityLogicType _attackType;
        public AttackAbilityLogicType AttackType => _attackType;

        public override bool CancelableWhileOnCooldown => false;
        public override bool CancelableWhileInProgress => true;
        public override bool ManuallyCancelable => true;

        public override void SelectAbility(GridEntity selector, object selectData) {
            GameManager.Instance.EntitySelectionManager.SelectTargetableAbility(this, selector.Team, null);
        }

        public override bool TryUseAbilityAutomatically(GridEntity selector, GridEntity target, GridEntity.TargetType targetType, Vector2Int targetCell) {
            throw new NotImplementedException();
        }

        protected override AbilityLegality AbilityLegalImpl(AttackAbilityParameters parameters, GridEntity entity, GameTeam team, out string failureReason) {
            failureReason = null;
            return AbilityLegality.Legal;
        }

        public override AbilityLegality CanEntityUseAbility(GridEntity entity, GameTeam team, out string failureReason) {
            failureReason = null;
            return CanAttackTarget(entity);
        }

        protected override IAbility CreateAbilityImpl(AttackAbilityParameters parameters, GridEntity performer, GameTeam? overrideTeam) {
            return new AttackAbility(this, parameters, performer, overrideTeam);
        }

        public override IAbilityParameters DeserializeParametersFromJson(Dictionary<string, object> json) {
            GridEntity target = GameManager.Instance.CommandManager.EntityCollection.GetEntityByID((long)json["Target"]);
            GridEntity reactionTarget = (long)json["ReactionTarget"] == 0 ? null : GameManager.Instance.CommandManager.EntityCollection.GetEntityByID((long)json["ReactionTarget"]);
            return new AttackAbilityParameters {
                Target = target,
                Destination = ((string)json["Destination"]).ToVector2Int(),
                Reaction = (bool)json["Reaction"],
                ReactionTarget = reactionTarget
            };
        }

        public bool CanTargetCell(Vector2Int cellPosition, GridEntity selectedEntity, GameTeam selectorTeam, System.Object targetData, out string whyNot) {
            whyNot = null;
            AbilityLegality legality = CanAttackTarget(selectedEntity);
            return legality == AbilityLegality.Legal;
        }

        private AbilityLegality CanAttackTarget(GridEntity selector) {
            if (selector == null) return AbilityLegality.IndefinitelyIllegal;
            return AbilityLegality.Legal;    // This is just an a-move, so can always do that
        }

        public void DoTargetableAbility(Vector2Int cellPosition, GridEntity selectedEntity, GameTeam selectorTeam, System.Object targetData) {
            GridEntity target = GameManager.Instance.GetTopEntityAtLocation(cellPosition);    // Only able to target the top entity!
            if (target != null && target.Team == selectedEntity.Team) {
                target = null;
            }
            GameManager.Instance.AbilityAssignmentManager.StartPerformingAbility(selectedEntity, this, new AttackAbilityParameters {
                    Target = target, 
                    Destination = cellPosition
                }, true, true, true, true);
            selectedEntity.SetTargetLocation(cellPosition, null, PathVisualizer.PathType.AttackMove);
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

        public string AbilityVerb => "attack";
        public bool ShowIconOnGridWhenSelected => true;
        public bool DeselectAfterAttempt => true;
        public List<MouseClick> DefaultAllowableClicks => new() { MouseClick.Left };
    }
}