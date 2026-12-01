using System;
using System.Collections.Generic;
using Gameplay.Entities;
using Gameplay.Entities.Abilities;
using UnityEngine;

namespace Gameplay.Config.Abilities {
    [CreateAssetMenu(menuName = "Abilities/HealAbilityData")]
    public class HealAbilityDataAsset : BaseAbilityDataAsset<HealAbilityData, HealAbilityParameters> { }

    /// <summary>
    /// A <see cref="AbilityDataBase{T}"/> configuration for healing a friendly unit.
    /// </summary>
    [Serializable]
    public class HealAbilityData : AbilityDataBase<HealAbilityParameters> {
        public int HealAmount;
        public override bool CancelableWhileOnCooldown => true;
        public override bool CancelableWhileInProgress => false;
        public override bool ManuallyCancelable => false;
        public override IAbilityParameters OnStartParameters => new HealAbilityParameters { Target = null };

        public override string GetHealTooltipMessage() {
            return $"Heals occupying units by {HealAmount} HP every {CooldownDuration}s.";
        }
        
        public override void SelectAbility(GridEntity selector, object selectData) {
            // Nothing to do
        }

        public override bool TryUseAbilityAutomatically(GridEntity selector, GridEntity target, GridEntity.TargetType targetType, Vector2Int targetCell) {
            throw new NotImplementedException();
        }

        protected override AbilityLegality AbilityLegalImpl(HealAbilityParameters parameters, GridEntity entity, GameTeam team, out string failureReason) {
            failureReason = null;
            return AbilityLegality.Legal;
        }

        public override AbilityLegality CanEntityUseAbility(GridEntity entity, GameTeam team, out string failureReason) {
            failureReason = null;
            return AbilityLegality.Legal;
        }

        protected override IAbility CreateAbilityImpl(HealAbilityParameters parameters, GridEntity performer, GameTeam? overrideTeam) {
            return new HealAbility(this, parameters, performer, overrideTeam);
        }

        public override IAbilityParameters DeserializeParametersFromJson(Dictionary<string, object> json) {
            return new HealAbilityParameters {
                Target = GameManager.Instance.CommandManager.EntityCollection.GetEntityByID((long)json["Target"])
            };
        }
    }
}