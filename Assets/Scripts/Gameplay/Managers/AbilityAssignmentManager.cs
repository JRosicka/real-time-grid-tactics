using System.Collections.Generic;
using System.Linq;
using Audio;
using Gameplay.Config;
using Gameplay.Config.Abilities;
using Gameplay.Entities;
using Gameplay.Entities.Abilities;
using Scenes;
using UnityEngine;

namespace Gameplay.Managers {
    /// <summary>
    /// Handles performing local entity-specific ability operations like performing, queueing, and expiring abilities for a
    /// <see cref="GridEntity"/>
    /// </summary>
    public class AbilityAssignmentManager {
        private ICommandManager CommandManager => GameManager.Instance.CommandManager;

        #region Availability checks
        
        public AbilityLegality CanEntityUseAbility(GridEntity entity, IAbilityData data, bool ignoreBlockingTimers, GameTeam team, out string failureReason) {
            failureReason = null;
            
            // Is this entity set up to use this ability?
            if (!entity.Abilities.Contains(data)) {
                return AbilityLegality.IndefinitelyIllegal;
            }

            // Do we own the requirements for this ability?
            List<PurchasableData> ownedPurchasables = GameManager.Instance.GetPlayerForTeam(team)?
                .OwnedPurchasablesController.OwnedPurchasables ?? new List<PurchasableData>();
            if (data.Requirements.Any(r => !ownedPurchasables.Contains(r))) {
                return AbilityLegality.IndefinitelyIllegal;
            }
            
            // Are there any active timers blocking this ability?
            if (!ignoreBlockingTimers && entity.ActiveTimers.Any(t => t.DoesBlockChannelForTeam(data.Channel, team))) {
                return AbilityLegality.NotCurrentlyLegal;
            }

            return data.CanEntityUseAbility(entity, team, out failureReason);
        }

        public bool IsAbilityChannelOnCooldownForEntity(GridEntity entity, AbilityChannel channel, out List<AbilityTimer> timers) {
            timers = entity.ActiveTimers.Where(t => t.Ability.AbilityData.Channel == channel).ToList();
            return timers.Count > 0;
        }
        
        #endregion
        #region Perform

        public bool StartPerformingAbility(GridEntity entity, IAbilityData abilityData, IAbilityParameters parameters, 
                                    bool fromInput, bool startPerformingEvenIfOnCooldown, bool clearOtherAbilities, 
                                    bool recordForReplay, GameTeam? overrideTeam = null) {
            GameTeam team = overrideTeam ?? entity.Team;
            if (entity.BuildQueue != null && abilityData.TryingToPerformCancelsBuilds) {
                entity.BuildQueue.CancelAllBuilds(team);
            }

            AbilityLegality legality = abilityData.AbilityLegal(parameters, entity, startPerformingEvenIfOnCooldown, team, out string failureReason);
            if (legality == AbilityLegality.IndefinitelyIllegal) {
                if (!string.IsNullOrEmpty(failureReason)) {
                    GameManager.Instance.AlertTextDisplayer.DisplayAlert(failureReason);
                }
                entity.AbilityFailed(abilityData);
                return false;
            }
            
            if (abilityData is not AttackAbilityData && entity.LastAttackedEntityValue is not null) {
                // Clear the targeted entity since we are telling this entity to do something else
                entity.LastAttackedEntity.UpdateValue(new NetworkableGridEntityValue(null));
            }
            
            IAbility abilityInstance = abilityData.CreateAbility(parameters, entity, overrideTeam);
            
            if (clearOtherAbilities) { 
                CancelAllAbilities(entity, false); 
            }

            // Also sets the ability's UID
            CommandManager.StartPerformingAbility(abilityInstance, fromInput);

            // TODO if we add replay recording for MP games, this should probably be moved to AbstractCommandManager.DoStartPerformingAbility so it actually executes on the server
            if (recordForReplay) {
                TryRecordAbility(entity, abilityInstance, fromInput, startPerformingEvenIfOnCooldown, clearOtherAbilities, overrideTeam);
            }

            if (fromInput && abilityData.TriggersEntityOrderVoiceLine) {
                GameAudio.Instance.EntityOrderSound(entity);
            }

            GameAudio.Instance.AbilityPerformedSound(abilityData);
            
            return true;
        }

        private void TryRecordAbility(GridEntity performer, IAbility ability, bool fromInput, bool performEvenIfOnCooldown, bool clearOtherAbilities, GameTeam? overrideTeam) {
            GameManager.Instance.ReplayManager.TryRecordAbility(performer, ability, fromInput, performEvenIfOnCooldown, clearOtherAbilities, overrideTeam);
        }
        
        public void PerformOnStartAbilitiesForEntity(GridEntity entity) {
            foreach (IAbilityData abilityData in entity.Abilities.Where(a => a.PerformOnStart)) {
                StartPerformingAbility(entity, abilityData, abilityData.OnStartParameters, false, true, false, false);
            }
            foreach (IAbilityData abilityData in entity.Abilities.Where(a => a.CooldownOnStart)) {
                IAbility newAbility = abilityData.CreateAbility(abilityData.OnStartParameters, entity, null);
                AddToAbilityTimer(entity, newAbility, abilityData.CooldownDuration, float.MaxValue);
            }
        }

        public void QueueAbility(GridEntity entity, IAbilityData abilityData, IAbilityParameters parameters, IAbility abilityToDependOn) {
            AbilityLegality legality = abilityData.AbilityLegal(parameters, entity, true, abilityToDependOn.PerformerTeam, out string failureReason);
            if (legality == AbilityLegality.IndefinitelyIllegal) {
                if (!string.IsNullOrEmpty(failureReason)) {
                    GameManager.Instance.AlertTextDisplayer.DisplayAlert(failureReason);
                }
                entity.AbilityFailed(abilityData);
                return;
            }
            
            IAbility abilityInstance = abilityData.CreateAbility(parameters, entity, null);
            CommandManager.QueueAbility(abilityInstance, abilityToDependOn);
        }
        
        #endregion
        #region Expire abilities
        
        /// <summary>
        /// Server method. Clear the ability timer locally if the ability is active, otherwise remove it from the
        /// set of in-progress abilities.
        /// </summary>
        public void CancelAbility(GridEntity entity, IAbility ability, bool recordForReplay) {
            if (recordForReplay) {
                GameManager.Instance.ReplayManager.TryRecordCancelAbility(entity, ability);
            }
            ability.Cancel();
            ExpireTimerForAbility(entity, ability, true);
            
            // The ability might be in-progress, so remove it from the set
            IAbility localAbility = entity.InProgressAbilities.FirstOrDefault(a => a.UID == ability.UID);
            if (localAbility != null) {
                if (RemoveAbility(entity, localAbility)) {
                    CommandManager.AbilityExecutor.MarkInProgressAbilitiesDirty(entity);
                }
            }
        }

        public void CancelAllAbilities(GridEntity entity, bool recordForReplay) {
            List<IAbility> abilities = new List<IAbility>(entity.InProgressAbilities);
            abilities.ForEach(a => GameManager.Instance.CommandManager.CancelAbility(a, recordForReplay));
        }
        
        /// <summary>
        /// Remove the ability from the in-progress abilities set (here on the server)
        /// </summary>
        /// <returns>True if the ability was actually removed, otherwise false</returns>
        private bool RemoveAbility(GridEntity entity, IAbility ability) {
            IAbility abilityInstance = entity.InProgressAbilities.FirstOrDefault(t => t.UID == ability.UID);
            if (abilityInstance == null) {
                // This can happen if the whole set of in-progress abilities was cleared between sending the remove command and now
                return false;
            }

            entity.InProgressAbilities.Remove(abilityInstance);
            return true;
        }
        
        /// <summary>
        /// Client method. Returns true if the timer was active and successfully expired, otherwise false.
        /// </summary>
        public bool ExpireTimerForAbility(GridEntity entity, IAbility ability, bool canceled) {
            // Find the timer with the indicated ability. The timers themselves are not synchronized, but
            // since their abilities are we can use those. 
            AbilityTimer abilityTimer = entity.ActiveTimers.FirstOrDefault(t => t.Ability.UID == ability.UID);
            if (abilityTimer == null) return false;

            if (canceled && !ability.AbilityData.CancelableWhileOnCooldown) {
                // Can't cancel this ability's cooldown timer
                return false;
            }
            
            // The ability is indeed active, so cancel it
            abilityTimer.Expire(canceled);
            entity.ActiveTimers.Remove(abilityTimer);
            entity.TriggerAbilityCooldownExpired(ability, abilityTimer, canceled);

            return true;
        }

        #endregion
        
        /// <summary>
        /// Add time to the movement cooldown timer due to another ability being performed.
        /// If there is an active cooldown timer, then this amount is added to that timer.
        /// Otherwise, a new cooldown timer is added with this amount.
        /// </summary>
        public void AddMovementTime(GridEntity entity, float timeToAdd) {
            MoveAbilityData moveAbilityData = entity.GetAbilityData<MoveAbilityData>();
            if (moveAbilityData == null) return;
            Vector2Int? location = entity.Location;
            if (location == null) return;
            
            MoveAbility newAbility = new MoveAbility(moveAbilityData, new MoveAbilityParameters {
                Destination = location.Value,
                NextMoveCell = location.Value,
                BlockedByOccupation = false
            }, entity, null);
            
            AddToAbilityTimer(entity, newAbility, timeToAdd, moveAbilityData.CooldownDuration);
        }
        
        /// <summary>
        /// Add time to the attack cooldown timer due to another ability being performed.
        /// If there is an active cooldown timer, then this amount is added to that timer.
        /// Otherwise, a new cooldown timer is added with this amount.
        /// </summary>
        public void AddAttackTime(GridEntity entity, float timeToAdd, bool allowPastMax) {
            AttackAbilityData attackAbilityData = entity.GetAbilityData<AttackAbilityData>();
            if (attackAbilityData == null) return;

            AttackAbility newAbility = new AttackAbility(attackAbilityData, new AttackAbilityParameters(), entity);
            float maxTotalTime = allowPastMax ? float.MaxValue : attackAbilityData.CooldownDuration;
            AddToAbilityTimer(entity, newAbility, timeToAdd, maxTotalTime);
        }
        
        private void AddToAbilityTimer(GridEntity entity, IAbility ability, float timeToAdd, float maxTotalTime) {
            List<AbilityTimer> activeTimersCopy = new List<AbilityTimer>(entity.ActiveTimers);
            AbilityTimer timer = activeTimersCopy.FirstOrDefault(t => t.Ability.GetType() == ability.GetType());
            if (timer != null) {
                if (timer.Expired) {
                    Debug.LogWarning($"Tried to add {ability.GetType()} cooldown timer time from another ability, but that " +
                                     "timer is expired. Adding new cooldown timer instead. This might not behave correctly.");
                } else {
                    // Clamp to what would put the timer at the max
                    timeToAdd = Mathf.Clamp(timeToAdd, 0, maxTotalTime - timer.TimeRemaining);
                    
                    // Add this time to the current cooldown timer
                    entity.AddTimeToAbilityTimer(timer.Ability, timeToAdd);
                    return;
                }
            }
            
            // Since we won't actually be performing this ability, we need to generate a UID for it now
            string abilityType = ability.AbilityData.ContentResourceID;
            string uid = "";
            if (GameTypeTracker.Instance.GameIsNetworked && !GameTypeTracker.Instance.HostForNetworkedGame) {
                // MP client. Hack - use a different set of UIDs than what the server creates
                uid += "client_";
            }

            uid += $"{ability.Performer.UID}_{abilityType}_{ability.Performer.AbilityInstanceCount[abilityType]++}";
            ability.UID = uid;
            
            // Add a new cooldown timer
            entity.CreateAbilityTimer(ability, timeToAdd);
        }
    }
}