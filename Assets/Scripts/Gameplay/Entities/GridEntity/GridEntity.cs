using System;
using System.Collections.Generic;
using System.Linq;
using Audio;
using Gameplay.Config;
using Gameplay.Config.Abilities;
using Gameplay.Config.DeathAction;
using Gameplay.Entities.Abilities;
using Gameplay.Entities.BuildQueue;
using Gameplay.Entities.DeathAction;
using Gameplay.Entities.Upgrades;
using Gameplay.Managers;
using Gameplay.UI;
using JetBrains.Annotations;
using Mirror;
using Scenes;
using UnityEngine;

namespace Gameplay.Entities {
    /// <summary>
    /// Represents an entity that exists at a specific position on the gameplay grid.
    /// Has an <see cref="IInteractBehavior"/> field to handle player input.
    /// </summary>
    public class GridEntity : NetworkBehaviour {
        // GameManager getters
        private static ICommandManager CommandManager => GameManager.Instance?.CommandManager;
        private static AbilityAssignmentManager AbilityAssignmentManager => GameManager.Instance.AbilityAssignmentManager;

        #region Fields
        
        [Header("References")]
        public Canvas ViewCanvas;
        public ClientsStatusHandler InitializationStatusHandler;
        public ClientsStatusHandler DeathStatusHandler;
        public GridEntityHPHandler HPHandler;

        [Header("Config")] 
        public string UnitName;
        public GameTeam Team;
        public long UID;
        public string DisplayName => EntityData.ID;
        public List<EntityTag> Tags => EntityData.Tags;
        public IEnumerable<IAbilityData> Abilities => EntityData.Abilities.Select(a => a.Content);

        [Header("Stats")]
        public int MaxHP;
        public float MoveTime;
        public int Damage;

        // NetworkableFields and composition objects
        public NetworkableField CurrentResources;
        public ResourceAmount CurrentResourcesValue => (ResourceAmount)CurrentResources.Value;
        public NetworkableField TargetLocationLogic;
        public TargetLocationLogic TargetLocationLogicValue => (TargetLocationLogic)TargetLocationLogic.Value;
        private NetworkableField _location;
        public IBuildQueue BuildQueue;
        [CanBeNull] // If not yet initialized on the client
        public IInteractBehavior InteractBehavior;
        private bool _normallyWouldBeAnEnemyButIsControllableDueToCheats;
        private NetworkableField _killCountField;
        public int KillCount => ((NetworkableIntegerValue)_killCountField?.Value)?.Value ?? 0;
        private NetworkableField _incomeRateField;
        public int IncomeRate => ((NetworkableIntegerValue)_incomeRateField?.Value)?.Value ?? 0;
        private NetworkableField _timerSpeedMultiplierField;
        public float TimerSpeedMultiplier => ((NetworkableFloatValue)_timerSpeedMultiplierField?.Value)?.Value ?? 0;
        private NetworkableField _slowMoveSpeedMultiplierField;
        public float SlowMoveSpeedMultiplier => ((NetworkableFloatValue)_slowMoveSpeedMultiplierField?.Value)?.Value ?? 0;
        private NetworkableField _additionalMovementTimeFromAttackingField;
        public float AdditionalMovementTimeFromAttacking => ((NetworkableFloatValue)_additionalMovementTimeFromAttackingField?.Value)?.Value ?? 0;
        private NetworkableField _holdingPositionNetworkableField;
        public bool HoldingPosition => ((NetworkableBoolValue)_holdingPositionNetworkableField?.Value)?.Value ?? false;
        private NetworkableField _lockedFromFriendlyUnitsEnteringField;
        // Only relevant for structures that can share with friendly units
        private bool LockedFromFriendlyUnitsEntering => ((NetworkableBoolValue)_lockedFromFriendlyUnitsEnteringField?.Value)?.Value ?? false;
        private NetworkableField _activeBoostsField;
        private BoostRegistrations ActiveBoosts => ((NetworkableBoostRegistrationsValue)_activeBoostsField?.Value)?.Value ?? new BoostRegistrations();
        public NetworkableField CarriedEntitiesField;
        [NotNull] public List<GridEntity> CarriedEntities => ((NetworkableGridEntityListValue)CarriedEntitiesField.Value)?.Value ?? new List<GridEntity>();
        private NetworkableField _carryCapacityField;
        public int CarryCapacity => ((NetworkableIntegerValue)_carryCapacityField.Value)?.Value ?? 0;
        public NetworkableField ArmorField;
        public int Armor => ((NetworkableIntegerValue)ArmorField.Value)?.Value ?? 0;
        private NetworkableField _carriedField;
        private bool Carried => ((NetworkableBoolValue)_carriedField?.Value)?.Value ?? false;
        private NetworkableField _siegeStateField;
        public SiegeState SiegeState => ((NetworkableSiegeStateValue)_siegeStateField?.Value)?.Value ?? SiegeState.Unsieged;
        private NetworkableField _rangeField;
        public int Range => ((NetworkableIntegerValue)_rangeField?.Value)?.Value ?? EntityData.Range;

        // Abilities
        /// <summary>
        /// This entity's active abilities.
        /// </summary>
        public List<AbilityTimer> ActiveTimers = new();
        /// <summary>
        /// This entity's abilities that we have started to perform and have not yet completed
        /// </summary>
        public List<IAbility> InProgressAbilities = new();
        /// <summary>
        /// This entity's queued abilities. Each ability stores the UID of the ability it depends upon. Only updated on server. 
        /// </summary>
        public List<IAbility> QueuedAbilities = new();
        /// <summary>
        /// Updated client-side. Tracks the number of instances of each ability type that this entity has performed
        /// (i.e. put in progress) on a per-ability-type basis.  
        /// </summary>
        public Dictionary<string, int> AbilityInstanceCount = new();

        // Misc fields and properties
        [HideInInspector] 
        public bool Registered; // Server field
        [HideInInspector] 
        public EntityData EntityData;
        public NetworkableField LastAttackedEntity;
        public GridEntity LastAttackedEntityValue => ((NetworkableGridEntityValue)LastAttackedEntity.Value)?.Value;
        public bool Interactable { get; private set; }
        public bool CanTargetThings => Range > 0;
        public bool CanMoveOrRally => MoveTime > 0;
        public bool CanMove => CanMoveOrRally && !EntityData.IsStructure;
        /// <summary>
        /// Null if the entity is unregistered (or not yet registered)
        /// </summary>
        public Vector2Int? Location {
            get {
                if (_location == null || _location.Value == null) {
                    Debug.LogWarning("Location is null!!");
                }
                return ((NetworkableVector2IntegerValue)_location?.Value)?.Value;
            }
        }

        [CanBeNull] public GameplayTile CurrentTileType {
            get {
                Vector2Int? location = Location;
                return location == null ? null : GameManager.Instance.GridController.GridData.GetCell(location.Value).Tile;
            }
        }
        public bool DeadOrDying => this == null || HPHandler.MarkedForDeath || _unregistered;

        public List<IDeathAction> DeathActions = new();
        
        public bool FriendlyUnitsCanShareCell => EntityData.FriendlyUnitsCanShareCell && !LockedFromFriendlyUnitsEntering;
        
        // Client flag
        private bool _unregistered;
        public GridEntityView View { get; private set; }
        
        // Events
        public event Action<IAbility, AbilityTimer> AbilityPerformedEvent;
        public event Action<IAbility, AbilityTimer> AbilityTimerStartedEvent;
        public event Action<IAbility, AbilityTimer> AbilityTimerExpiredEvent;
        public event Action<IAbility, AbilityTimer> PerformAnimationEvent;
        public event Action<IUpgrade> UpgradeAppliedEvent;
        public event Action<IUpgrade> UpgradeRemovedEvent;
        public event Action SelectedEvent;
        public event Action DeselectedEvent;
        public event Action<bool> TargetedEvent;
        public event Action UnregisteredEvent;
        // Needs to happen right after UnregisteredEvent, probably. Keep separate. 
        public event Action KilledEvent;
        public event Action<int> KillCountChanged;
        public event Action<int> IncomeRateChanged;
        public event Action<bool> HoldingPositionChangedEvent;
        public event Action<List<IAbility>> InProgressAbilitiesUpdatedEvent;
        // The local player's FoW state has changed
        public event Action<bool> FogOfWarHiddenStatusChangedEvent;
        public event Action<BoostRegistrations> BoostRegistrationsChanged;
        public event Action<bool> CarriedStateChanged;
        public event Action<SiegeState> SiegeStateChanged;
        public event Action<int> RangeChanged;
        
        /// <summary>
        /// Only triggered on server
        /// </summary>
        public event Action EntityMovedEvent;
        public event Action EntityMovedClientEvent;

        public event Action<GridEntity, GridEntity> AttackTargetUpdated;
        
        #endregion
        #region Initialization
        
        private void Awake() {
            CurrentResources = new NetworkableField(this, nameof(CurrentResources), new ResourceAmount());
            TargetLocationLogic = new NetworkableField(this, nameof(TargetLocationLogic), new TargetLocationLogic());
            _location = new NetworkableField(this, nameof(_location), new NetworkableVector2IntegerValue(null));
            LastAttackedEntity = new NetworkableField(this, nameof(LastAttackedEntity), new NetworkableGridEntityValue(null));
            _killCountField = new NetworkableField(this, nameof(_killCountField), new NetworkableIntegerValue(0));
            _incomeRateField = new NetworkableField(this, nameof(_incomeRateField), new NetworkableIntegerValue(0));
            _timerSpeedMultiplierField = new NetworkableField(this, nameof(_timerSpeedMultiplierField), new NetworkableFloatValue(1f));
            _slowMoveSpeedMultiplierField = new NetworkableField(this, nameof(_slowMoveSpeedMultiplierField), new NetworkableFloatValue(1f));
            _additionalMovementTimeFromAttackingField = new NetworkableField(this, nameof(_additionalMovementTimeFromAttackingField), new NetworkableFloatValue(0));
            _holdingPositionNetworkableField = new NetworkableField(this, nameof(_holdingPositionNetworkableField), new NetworkableBoolValue(false));
            _lockedFromFriendlyUnitsEnteringField = new NetworkableField(this, nameof(_lockedFromFriendlyUnitsEnteringField), new NetworkableBoolValue(false));
            _activeBoostsField = new NetworkableField(this, nameof(_activeBoostsField), new NetworkableBoostRegistrationsValue(new BoostRegistrations()));
            CarriedEntitiesField = new NetworkableField(this, nameof(CarriedEntitiesField), new NetworkableGridEntityListValue(new List<GridEntity>()));
            _carryCapacityField = new NetworkableField(this, nameof(_carryCapacityField), new NetworkableIntegerValue(0));
            ArmorField = new NetworkableField(this, nameof(ArmorField), new NetworkableIntegerValue(0));
            _carriedField = new NetworkableField(this, nameof(_carriedField), new NetworkableBoolValue(false));
            _siegeStateField = new NetworkableField(this, nameof(_siegeStateField), new NetworkableSiegeStateValue(SiegeState.Unsieged));
            _rangeField = new NetworkableField(this, nameof(_rangeField), new NetworkableIntegerValue(0));
        }

        /// <summary>
        /// Initialization method ran only on the server, before <see cref="ClientInitialize"/>.
        /// </summary>
        public void ServerInitialize(EntityData data, GameTeam team, Vector2Int spawnLocation, long entityUID) {
            EntityData = data;
            Team = team;
            UID = entityUID;
            
            foreach (AbilityDataScriptableObject abilityData in data.Abilities) {
                AbilityInstanceCount[abilityData.Content.ContentResourceID] = 0;
            }
            
            // We call this later on the client, but we need the stats set up immediately on the server too (at least for rallying) 
            SetupStats();

            // NetworkableFields
            HPHandler.SetCurrentHP(EntityData.HP, false, false);
            CurrentResources.UpdateValue(EntityData.StartingResourceSet);
            _location.UpdateValue(new NetworkableVector2IntegerValue(spawnLocation));

            int startingIncomeRate = GetAbilityData<IncomeAbilityData>()?.ResourceAmountIncome.Amount ?? 0;
            if (startingIncomeRate != 0) {
                SetIncomeRate(startingIncomeRate);
            }
            
            TargetLocationLogic.ValueChanged += TargetLocationLogicChanged;
            TargetLocationLogic.UpdateValue(new TargetLocationLogic(EntityData.CanRally, spawnLocation, null, PathVisualizer.PathType.Move, false));
            LastAttackedEntity.UpdateValue(new NetworkableGridEntityValue(null));
            if (data.BaseCarryCapacity > 0) {
                _carryCapacityField.UpdateValue(new NetworkableIntegerValue(data.BaseCarryCapacity));
            }
            if (data.ArmorBonus > 0) {
                ArmorField.UpdateValue(new NetworkableIntegerValue(data.ArmorBonus));
            }
            _rangeField.UpdateValue(new NetworkableIntegerValue(EntityData.Range));
            
            // Set up death actions
            foreach (DeathActionData deathActionData in EntityData.DeathActions) {
                DeathActions.Add(deathActionData.CreateDeathAction());
            }
        }
        
        [ClientRpc]
        public void RpcInitialize(EntityData data, GameTeam team, bool built, long entityUID, Vector2Int spawnerLocation, bool playSpawnAnimation) {
            transform.parent = CommandManager.SpawnBucket;
            ClientInitialize(data, team, built, entityUID, spawnerLocation, playSpawnAnimation);
        }

        /// <summary>
        /// Initialization that runs on each client
        /// </summary>
        public void ClientInitialize(EntityData data, GameTeam team, bool built, long entityUID, Vector2Int spawnerLocation, bool playSpawnAnimation) {
            EntityData = data;
            Team = team;
            UID = entityUID;
            GameTeam localPlayerTeam = GameManager.Instance.LocalTeam;

            // Might have already been initialized on the server
            if (AbilityInstanceCount.Count == 0) {
                foreach (AbilityDataScriptableObject abilityData in data.Abilities) {
                    AbilityInstanceCount[abilityData.Content.ContentResourceID] = 0;
                }
            }

            if (localPlayerTeam == GameTeam.Spectator) {
                InteractBehavior = new UnownedInteractBehavior();
            } else if (Team == GameTeam.Neutral) {
                if (data.ControllableByAllPlayers) {
                    InteractBehavior = new OwnerInteractBehavior(this);
                } else {
                    InteractBehavior = new UnownedInteractBehavior();
                }
            } else if (Team == localPlayerTeam) {
                InteractBehavior = new OwnerInteractBehavior(this);
                if (built) {
                    // Play the sound effect
                    GameAudio.Instance.EntityFinishedBuildingSound(EntityData, spawnerLocation);
                }
            } else if (GameManager.Instance.Cheats.ControlAllPlayers) {
                _normallyWouldBeAnEnemyButIsControllableDueToCheats = true;
                InteractBehavior = new OwnerInteractBehavior(this);
            } else {
                InteractBehavior = new EnemyInteractBehavior();
            }

            BuildQueue = data.CanBuild 
                ? data.ControllableByAllPlayers 
                    ? new SharedBuildableBuildQueue(this, data.BuildQueueSize)
                    : new BuildableBuildQueue(this, data.BuildQueueSize) 
                : new NullBuildQueue();

            SetupStats();
            SetupView(spawnerLocation, playSpawnAnimation);
            
            // Set up view portion of any in-progress upgrades
            IGamePlayer player = GameManager.Instance.GetPlayerForTeam(team);
            player?.OwnedPurchasablesController.Upgrades.ApplyUpgradeAnimations(this);
            
            // Set of fog of war
            if (GameManager.Instance.FogOfWarManager == null) {
                GameManager.Instance.FogOfWarInitialized += InitializeFoW;
            } else {
                InitializeFoW();
            }
            
            InitializationStatusHandler.Initialize(null, nameof(InitializationStatusHandler));
            InitializationStatusHandler.SetLocalClientReady();
            DeathStatusHandler.Initialize(OnEntityReadyToDie, nameof(DeathStatusHandler));
            LastAttackedEntity.ValueChanged += UpdateAttackTarget;
            TargetLocationLogic.ValueChanged += UpdateAttackTarget;
            _killCountField.ValueChanged += (_, _, _) => KillCountChanged?.Invoke(KillCount);
            _incomeRateField.ValueChanged += (_, _, _) => IncomeRateChanged?.Invoke(IncomeRate);
            _holdingPositionNetworkableField.ValueChanged += (_, _, _) => HoldingPositionChangedEvent?.Invoke(HoldingPosition);
            _lockedFromFriendlyUnitsEnteringField.ValueChanged += UpdateLockStatus;
            _activeBoostsField.ValueChanged += (_, _, _) => BoostRegistrationsChanged?.Invoke(ActiveBoosts);
            _carriedField.ValueChanged += (_, _, _) => CarriedStateChanged?.Invoke(Carried);
            _siegeStateField.ValueChanged += (_, _, _) => SiegeStateChanged?.Invoke(SiegeState);
            _rangeField.ValueChanged += (_, _, _) => RangeChanged?.Invoke(Range);

            Interactable = true;
        } 
        
        private void SetupStats() {
            MaxHP = EntityData.HP;
            MoveTime = EntityData.NormalMoveTime;
            Damage = EntityData.Damage;
        }
        
        private void Update() {
            List<AbilityTimer> activeTimersCopy = new List<AbilityTimer>(ActiveTimers);
            activeTimersCopy.ForEach(t => t.UpdateTimer(Time.deltaTime * TimerSpeedMultiplier * GetTotalBoostAmount()));
        }

        private void UpdateLockStatus(INetworkableFieldValue oldValue, INetworkableFieldValue newValue, string metadata) {
            GameManager.Instance.EntityLockTracker.TriggerLockStatusEvent(Team);
        }

        public void SetLockStatus(bool newStatus) {
            _lockedFromFriendlyUnitsEnteringField.UpdateValue(new NetworkableBoolValue(newStatus));
        }

        public void SetCarriedStatus(bool newStatus) {
            _carriedField.UpdateValue(new NetworkableBoolValue(newStatus));
        }

        public void SetSiegeState(SiegeState newState) {
            _siegeStateField.UpdateValue(new NetworkableSiegeStateValue(newState));
        }

        public void UpdateRange(int newRange) {
            _rangeField.UpdateValue(new NetworkableIntegerValue(newRange));
        }

        #endregion
        #region View

        private void SetupView(Vector2Int spawnerLocation, bool playSpawnAnimation) {
            int stackOrder = EntityData.GetStackOrder();
            ViewCanvas.sortingOrder = stackOrder;
            View = Instantiate(EntityData.ViewPrefab, ViewCanvas.transform);
            View.Initialize(this, stackOrder, spawnerLocation, playSpawnAnimation);
        }

        public void ToggleView(bool show) {
            View.ToggleView(show);
        }
        
        #endregion
        #region Target Location
        
        private void TargetLocationLogicChanged(INetworkableFieldValue oldValueBase, INetworkableFieldValue newValueBase, object metadata) {
            if (oldValueBase == null && newValueBase == null) return;
            TargetLocationLogic oldValue = (TargetLocationLogic)oldValueBase;
            TargetLocationLogic newValue = (TargetLocationLogic)newValueBase;

            void TryUnSubscribe() {
                if (oldValue.TargetEntity == null) return;
                oldValue.TargetEntity.EntityMovedEvent -= TargetEntityUpdated;
                oldValue.TargetEntity.UnregisteredEvent -= TargetEntityUpdated;
            }
            void TrySubscribe() {
                if (newValue.TargetEntity == null) return;
                // TODO this might cause memory leaks, since I don't know of a good way to unregister these events since we are not guaranteed to call SyncTargetLocationLogic from the server. 
                newValue.TargetEntity.EntityMovedEvent += TargetEntityUpdated;
                newValue.TargetEntity.UnregisteredEvent += TargetEntityUpdated;
            }
            
            // This sort of weird branching is meant to ensure that listeners get properly unsubscribed and that we 
            // only subscribe the new target entity if it is actually new
            if (newValue == null) {
                TryUnSubscribe();
            } else if (oldValue == null) {
                TrySubscribe();
            } else if (oldValue.TargetEntity != newValue.TargetEntity) {
                TryUnSubscribe();
                TrySubscribe();
            }
        }
        private void TargetEntityUpdated() {
            Vector2Int? newLocation = TargetLocationLogicValue.TargetEntity == null ? null : TargetLocationLogicValue.TargetEntity.Location;
            if (newLocation == null) {
                SetTargetLocation(TargetLocationLogicValue.CurrentTarget, null, TargetLocationLogicValue.PathType);
            } else {
                SetTargetLocation(newLocation.Value, TargetLocationLogicValue.TargetEntity, TargetLocationLogicValue.PathType);
            }
        }
        public void SetTargetLocation(Vector2Int newTargetLocation, GridEntity targetEntity, PathVisualizer.PathType pathType, bool hidePathDestination = false) {
            TargetLocationLogic.UpdateValue(new TargetLocationLogic(TargetLocationLogicValue.CanRally, newTargetLocation, targetEntity, pathType, hidePathDestination));
        }

        private void UpdateAttackTarget(INetworkableFieldValue oldValue, INetworkableFieldValue newValue, string metadata) {
            AttackTargetUpdated?.Invoke(this, GetAttackTarget());
        }

        public GridEntity GetAttackTarget() {
            if (TargetLocationLogicValue.TargetEntity != null && (TargetLocationLogicValue.TargetEntity.Team != GameTeam.Neutral || TargetLocationLogicValue.TargetEntity.EntityData.Attackable)) {
                return TargetLocationLogicValue.TargetEntity;
            }

            if (LastAttackedEntityValue != null) {
                return LastAttackedEntityValue;
            }

            return null;
        }
        
        #endregion
        #region Selection and Inputs
        
        public void Select() {
            if (!Interactable) return;
            if (InteractBehavior != null) {
                InteractBehavior.Select(this);
                SelectedEvent?.Invoke();
            }
        }

        public void Deselect() {
            if (!Interactable) return;
            if (InteractBehavior != null) {
                DeselectedEvent?.Invoke();
            }
        }

        public void DisplayTargeted(bool show) {
            TargetedEvent?.Invoke(show);
        }

        /// <summary>
        /// Try to move or use an ability on the indicated location
        /// </summary>
        public void InteractWithCell(Vector2Int location) {
            if (!Interactable) return;
            InteractBehavior?.TargetCellWithUnit(this, location); 
        }

        public void ToggleControlFromCheat(bool controlEverything) {
            if (InteractBehavior == null) {
                Debug.LogWarning("Unset interact behavior, cheat will not work properly");
                return;
            }
            if (controlEverything && InteractBehavior is EnemyInteractBehavior) {
                _normallyWouldBeAnEnemyButIsControllableDueToCheats = true;
                InteractBehavior = new OwnerInteractBehavior(this);
            } else if (!controlEverything && _normallyWouldBeAnEnemyButIsControllableDueToCheats) {
                InteractBehavior = new EnemyInteractBehavior();
            }
        }

        #endregion
        #region AbilityTimers

        public void CreateAbilityTimer(IAbility ability, float overrideCooldownDuration = -1) {
            if (!GameTypeTracker.Instance.GameIsNetworked) {
                // SP
                DoCreateAbilityTimer(ability, overrideCooldownDuration);
            } else if (GameTypeTracker.Instance.HostForNetworkedGame) {
                // MP server. Make the timer immediately locally, and also make the RPC call to do it remotely. 
                DoCreateAbilityTimer(ability, overrideCooldownDuration); 
                RpcCreateAbilityTimer(ability, overrideCooldownDuration);
            }
            // Else MP client, do nothing
        }

        [ClientRpc]
        private void RpcCreateAbilityTimer(IAbility ability, float overrideCooldownDuration) {
            if (GameTypeTracker.Instance.HostForNetworkedGame) return;   // Don't make the timer on the server since it was already created locally there. 
            DoCreateAbilityTimer(ability, overrideCooldownDuration);
        }

        private void DoCreateAbilityTimer(IAbility ability, float overrideCooldownDuration) {
            AbilityTimer newTimer = new AbilityTimer(ability, overrideCooldownDuration);
            ActiveTimers.Add(newTimer);
            AbilityTimerStartedEvent?.Invoke(ability, newTimer);
        }

        public void AddTimeToAbilityTimer(IAbility ability, float timeToAdd) {
            if (!GameTypeTracker.Instance.GameIsNetworked) {
                // SP
                DoAddTimeToAbilityTimer(ability, timeToAdd);
            } else if (GameTypeTracker.Instance.HostForNetworkedGame) {
                // MP server
                RpcAddTimeToAbilityTimer(ability, timeToAdd);
            }
            // Else MP client, do nothing
        }
        
        [ClientRpc]
        private void RpcAddTimeToAbilityTimer(IAbility ability, float timeToAdd) {
            DoAddTimeToAbilityTimer(ability, timeToAdd);
        }

        private void DoAddTimeToAbilityTimer(IAbility ability, float timeToAdd) {
            List<AbilityTimer> activeTimersCopy = new List<AbilityTimer>(ActiveTimers);
            AbilityTimer timer = activeTimersCopy.FirstOrDefault(t => t.Ability.AbilityData == ability.AbilityData);
            if (timer == null) {
                Debug.Log("Tried to add time for an ability that does not currently have an active timer");
                return;
            }

            timer.AddTime(timeToAdd);
        }
        
        #endregion
        #region Abilities
        
        [CanBeNull]
        public TAbilityData GetAbilityData<TAbilityData>() where TAbilityData : IAbilityData {
            return (TAbilityData)EntityData.Abilities.FirstOrDefault(a => a.Content is TAbilityData)?.Content;
        }

        public IAbility GetAbilityByUID(string abilityUID) {
            return InProgressAbilities.Union(ActiveTimers.Select(t => t.Ability)).Union(QueuedAbilities).FirstOrDefault(a => a.UID == abilityUID);
        }

        public void TriggerAbilityCooldownExpired(IAbility ability, AbilityTimer abilityTimer, bool canceled) {
            AbilityTimerExpiredEvent?.Invoke(ability, abilityTimer);
            if (!canceled && ability.AbilityData.AnimateWhenCooldownComplete) {
                PerformAnimationEvent?.Invoke(ability, abilityTimer);
            }
        }
        
        public List<IAbility> GetCancelableAbilities(bool fromInput = true) {
            List<IAbility> abilities = new List<IAbility>();
            
            // Get cancelable ability timers
            abilities.AddRange(ActiveTimers
                .Select(t => t.Ability)
                .Where(a => a.AbilityData.CancelableWhileOnCooldown));
            
            // Get cancelable in-progress abilities
            abilities.AddRange(InProgressAbilities.Where(a => a.AbilityData.CancelableWhileInProgress));

            if (fromInput) {
                // Remove any abilities that can not be canceled manually
                abilities.RemoveAll(a => !a.ManuallyCancelable);
            }
            
            return abilities;
        }

        public List<IAbility> GetAbilities(List<Type> types) {
            return GetCancelableAbilities().Where(a => types.Contains(a.GetType())).ToList();
        }

        public void CancelAllAbilities() {
            List<IAbility> cancelableAbilities = GetCancelableAbilities();
            if (cancelableAbilities.Count > 0) {
                cancelableAbilities.ForEach(a => CommandManager.CancelAbility(a, true));
                    
                // Update the rally point
                var currentLocation = Location;
                // The location might be null if the entity is being destroyed 
                if (currentLocation != null) {
                    SetTargetLocation(currentLocation.Value, null, PathVisualizer.PathType.Move);
                }
            }
            
            // Also stop holding position
            ToggleHoldPosition(false, true);
        }
        
        public void UpdateInProgressAbilities(List<IAbility> newInProgressAbilitiesSet) {
            InProgressAbilities = newInProgressAbilitiesSet;
            GameManager.Instance.QueuedStructureBuildsManager.UpdateQueuedBuildsForEntity(this);
            InProgressAbilitiesUpdatedEvent?.Invoke(newInProgressAbilitiesSet);
        }
        
        /// <summary>
        /// Responds with any client-specific user-facing events for an ability being performed
        /// </summary>
        public void AbilityPerformed(IAbility abilityInstance) {
            AbilityTimer abilityTimer = ActiveTimers.FirstOrDefault(t => t.Ability.UID == abilityInstance.UID);
            if (abilityTimer == null && !abilityInstance.AbilityData.SendEffectPerformedEventsEvenWithNoTimer) {
                return;
            }

            if (abilityInstance is BuildAbility) {
                GameManager.Instance.QueuedStructureBuildsManager.UpdateQueuedBuildsForEntity(this); 
            }

            AbilityPerformedEvent?.Invoke(abilityInstance, abilityTimer);
            if (!abilityInstance.AbilityData.AnimateWhenCooldownComplete) {
                PerformAnimationEvent?.Invoke(abilityInstance, abilityTimer);
            }
        }

        /// <summary>
        /// Responds with any client-specific user-facing events for an ability failing to be performed. Occurs if
        /// ability validation check failed. 
        /// </summary>
        public void AbilityFailed(IAbilityData ability) {
            // TODO
        }
        
        #endregion
        #region Upgrades
        /// <summary>
        /// Responds with any client-specific user-facing events for an upgrade being applied
        /// </summary>
        public void UpgradeApplied(IUpgrade upgrade) {
            UpgradeAppliedEvent?.Invoke(upgrade);
        }
        public void UpgradeRemoved(IUpgrade upgrade) {
            UpgradeRemovedEvent?.Invoke(upgrade);
        }
        #endregion
        #region Moving
        
        public bool TryMoveToCell(Vector2Int targetCell, bool fromInput, bool recordForReplay, bool playTargetSound) {
            if (!CanMoveOrRally) return false;

            MoveAbilityData data = GetAbilityData<MoveAbilityData>();
            if (AbilityAssignmentManager.StartPerformingAbility(this, data, new MoveAbilityParameters {
                    Destination = targetCell, 
                    NextMoveCell = targetCell, 
                    BlockedByOccupation = true
                }, fromInput, true, true, recordForReplay)) {
                SetTargetLocation(targetCell, null, PathVisualizer.PathType.Move);
                if (playTargetSound) {
                    GameAudio.Instance.AbilityTargetedSound(data);
                }
            }
            return true;
        }
        
        // Triggered on server
        public void UpdateEntityLocation(Vector2Int? newLocation) {
            _location.UpdateValue(new NetworkableVector2IntegerValue(newLocation));
        }
        
        // Triggered on server
        public void TriggerEntityMovedEvent() {
            EntityMovedEvent?.Invoke();
            if (NetworkServer.active) {
                // MP server
                EntityMovedRpc();
            } else if (!NetworkClient.active) {
                // SP
                EntityMovedClientEvent?.Invoke();
            }
        }

        [ClientRpc]
        private void EntityMovedRpc() {
            EntityMovedClientEvent?.Invoke();
        }

        /// <summary>
        /// Whether this entity can move to (or rally to) a cell with the given tile, assuming it starts adjacent to it.
        /// </summary>
        public bool CanPathFindToTile(GameplayTile tile) {
            return !GameManager.Instance.TileAccessibilityManager.InaccessibleTiles(EntityDataForPathfinding()).Contains(tile);
        }

        public EntityData EntityDataForPathfinding() {
            return EntityData.OverrideEntityDataForPathfinding ?? EntityData;
        }
        
        /// <summary>
        /// The total amount of time it takes for this entity to move to a cell with the given tile, assuming it starts
        /// adjacent to it.
        /// </summary>
        public float MoveTimeToTile(GameplayTile tile) {
            if (!CanPathFindToTile(tile)) {
                return -1;
            }

            EntityData entityData = EntityDataForPathfinding();
            float normalMoveTime = entityData.NormalMoveTime;
            float extraMoveTimeFromTile = tile.GetMoveModifier(entityData.Tags) - 1;
            if (tile.IsSlowed(entityData.Tags)) {
                extraMoveTimeFromTile *= SlowMoveSpeedMultiplier;
            }
            return normalMoveTime + normalMoveTime * extraMoveTimeFromTile;
        }

        /// <summary>
        /// Server method
        /// </summary>
        public void ToggleHoldPosition(bool holdPosition, bool recordForReplay) {
            if (recordForReplay) {
                GameManager.Instance.ReplayManager.TryRecordHoldPosition(this, holdPosition);
            }

            SetHoldingPosition(holdPosition);

            if (!holdPosition) return;
            
            // Cancel any in-progress moves and attacks, but not target-attacks
            List<IAbility> abilities = InProgressAbilities.Where(a => a is MoveAbility or AttackAbility).ToList();
            abilities.ForEach(a => CommandManager.CancelAbility(a, false));

            if (Location != null && TargetLocationLogicValue.TargetEntity == null) {
                // We are not target a specific unit (via target-attack), so update the rally point
                SetTargetLocation(Location.Value, null, PathVisualizer.PathType.Move);
            }
        }
        
        #endregion
        #region Attacking

        public void TryAttack(Vector2Int targetCell, GridEntity targetEntity) {
            if (!CanMoveOrRally) return;

            if (targetEntity == null) {
                // Attack move
                AttackAbilityData data = GetAbilityData<AttackAbilityData>();
                if (data != null) {
                    if (AbilityAssignmentManager.StartPerformingAbility(this, data, new AttackAbilityParameters {
                            Destination = targetCell
                        }, false, true, true, false)) {
                        SetTargetLocation(targetCell, null, PathVisualizer.PathType.AttackMove);
                    }
                }
            } else {
                // Target attack
                TargetAttackAbilityData data = GetAbilityData<TargetAttackAbilityData>();
                if (data != null) {
                    if (AbilityAssignmentManager.StartPerformingAbility(this, data, new TargetAttackAbilityParameters {
                            Target = targetEntity,
                            LastKnownLocation = targetCell
                        }, false, true, true, false)) {
                        SetTargetLocation(targetCell, targetEntity, PathVisualizer.PathType.TargetAttack);
                    }
                }
            }
        }

        public void IncrementKillCount() {
            _killCountField.UpdateValue(new NetworkableIntegerValue(KillCount + 1));
        }

        public void SetIncomeRate(int newIncomeRate) {
            _incomeRateField.UpdateValue(new NetworkableIntegerValue(newIncomeRate));
        }

        public void SetTimerMultiplier(float newTimerMultiplier) {
            _timerSpeedMultiplierField.UpdateValue(new NetworkableFloatValue(newTimerMultiplier));
        }

        public void SetSlowMoveSpeedMultiplier(float newSlowMoveSpeedMultiplier) {
            _slowMoveSpeedMultiplierField.UpdateValue(new NetworkableFloatValue(newSlowMoveSpeedMultiplier));
        }

        public void SetAdditionalMovementTimeFromAttacking(float newAdditionalMovementTime) {
            _additionalMovementTimeFromAttackingField.UpdateValue(new NetworkableFloatValue(newAdditionalMovementTime));
        }

        private void SetHoldingPosition(bool newHoldingPosition) {
            _holdingPositionNetworkableField.UpdateValue(new NetworkableBoolValue(newHoldingPosition));
        }
        
        public void UpdateCarryCapacity(int carryCapacityChange) {
            _carryCapacityField.UpdateValue(new NetworkableIntegerValue(CarryCapacity + carryCapacityChange));
        }

        public void UpdateArmor(int armorChange) {
            ArmorField.UpdateValue(new NetworkableIntegerValue(Armor + armorChange));
        }

        /// <summary>
        /// Validation should be handled by the caller
        /// </summary>
        public void PickUpEntity(GridEntity entity) {
            List<GridEntity> entities = CarriedEntities;
            entities.Add(entity);
            CarriedEntitiesField.UpdateValue(new NetworkableGridEntityListValue(entities));
        }

        /// <summary>
        /// Validation should be handled by the caller
        /// </summary>
        public void DropEntity(GridEntity entity) {
            List<GridEntity> entities = CarriedEntities;
            entities.Remove(entity);
            CarriedEntitiesField.UpdateValue(new NetworkableGridEntityListValue(entities));
        }

        public float MovementTimeFromAttacking => EntityData.AddedMovementTimeFromAttacking + AdditionalMovementTimeFromAttacking;

        public enum TargetType {
            Attackable = 1,
            Ally = 2,
            Neutral = 3
        }

        public bool TryTargetEntity(GridEntity targetEntity, Vector2Int targetCell) {
            TargetType targetType = GetTargetType(targetEntity);

            foreach (AbilityDataScriptableObject abilityDataObject in EntityData.AbilitiesToAutomaticallyTargetEntitiesWith) {
                bool success = abilityDataObject.Content.TryUseAbilityAutomatically(this, targetEntity, targetType, targetCell);
                if (success) return true;
            }

            return false;
        }

        public TargetType GetTargetType(GridEntity targetEntity) {
            if (targetEntity == null) return TargetType.Neutral;
            if (!targetEntity.EntityData.Attackable && (targetEntity.Team == GameTeam.Neutral || Team == GameTeam.Neutral)) return TargetType.Neutral;
            return Team == targetEntity.Team ? TargetType.Ally : TargetType.Attackable;
        }
        
        public string GetAttackTooltipMessageFromAbilities() {
            string tooltipMessage = "";
            foreach (IAbilityData abilityData in Abilities) {
                string attackTooltipMessage = abilityData.GetAttackTooltipMessage(Team);
                if (string.IsNullOrEmpty(attackTooltipMessage)) continue;

                if (!string.IsNullOrEmpty(tooltipMessage)) {
                    tooltipMessage += "<br>";
                }
                tooltipMessage += attackTooltipMessage;
            }

            return tooltipMessage;
        }

        public string GetAttackTooltipMessageFromUpgrades(string currentTooltipMessage) {
            IGamePlayer player = GameManager.Instance.GetPlayerForTeam(this);
            if (player == null) return currentTooltipMessage;
            foreach (IUpgrade upgrade in player.OwnedPurchasablesController.Upgrades.GetOwnedUpgrades()) {
                string attackTooltipMessage = upgrade.GetAttackTooltipMessage(this);
                if (string.IsNullOrEmpty(attackTooltipMessage)) continue;
                
                if (!string.IsNullOrEmpty(currentTooltipMessage)) {
                    currentTooltipMessage += "<br>";
                }

                currentTooltipMessage += attackTooltipMessage;
            }

            return currentTooltipMessage;
        }

        public string GetMoveTooltipMessageFromUpgrades() {
            string currentTooltipMessage = "";
            IGamePlayer player = GameManager.Instance.GetPlayerForTeam(this);
            if (player == null) return currentTooltipMessage;
            foreach (IUpgrade upgrade in player.OwnedPurchasablesController.Upgrades.GetOwnedUpgrades()) {
                string moveTooltipMessage = upgrade.GetMoveTooltipMessage(this);
                if (string.IsNullOrEmpty(moveTooltipMessage)) continue;

                if (!string.IsNullOrEmpty(moveTooltipMessage)) {
                    moveTooltipMessage += "<br>";
                }

                currentTooltipMessage += moveTooltipMessage;
            }
            
            return currentTooltipMessage;
        }

        public string GetHealTooltipMessageFromAbilities() {
            string tooltipMessage = "";
            foreach (IAbilityData abilityData in Abilities) {
                string healTooltipMessage = abilityData.GetHealTooltipMessage();
                if (string.IsNullOrEmpty(healTooltipMessage)) continue;

                if (!string.IsNullOrEmpty(tooltipMessage)) {
                    tooltipMessage += "<br>";
                }
                tooltipMessage += healTooltipMessage;
            }

            return tooltipMessage;
        }
        
        public int GetStructureDefenseModifier() {
            if (EntityData.IsStructure) {
                return EntityData.SharedUnitArmorBonus;
            }

            if (!this.IsActive()) {
                return 0;
            }

            List<GridEntity> structuresAtLocation = GameManager.Instance.CommandManager.EntityCollection.EntitiesAtLocation(Location!.Value)?.Entities
                ?.Select(e => e.Entity).Where(e => e.EntityData.IsStructure).ToList() ?? new List<GridEntity>();
            foreach (GridEntity structure in structuresAtLocation) {
                // Return the damage modifier of any structures whose modifier should be applied to this entity
                if (structure.EntityData.SharedUnitDamageTakenModifierTags.Count == 0
                    || structure.EntityData.SharedUnitDamageTakenModifierTags.Any(t => EntityData.Tags.Contains(t))) {
                    return structure.EntityData.SharedUnitArmorBonus;
                }
            }

            return 0;
        }

        public int GetTerrainDefenseModifier() {
            return CurrentTileType == null ? 0 : CurrentTileType.GetDefenseModifier(EntityData);
        }

        public void TryRespondToAttack(GridEntity sourceEntity) {
            // Check for whether reactive attacks are enabled
            if (!GameManager.Instance.Configuration.ReactiveAttacksEnabled) return;
            
            // If we not an attacker, no response
            if (!EntityData.AttackByDefault) return;
            // If somehow no location (not registered), no response
            if (sourceEntity.Location == null) return;
            
            // Determine whether we should respond with an attack
            bool inProgressAbilitiesAllowResponse = InProgressAbilities.Count == 0;
            if (!inProgressAbilitiesAllowResponse) {
                if (HoldingPosition) {
                    // No response if we are holding position
                } else if (!InProgressAbilities.Any(a => a is AttackAbility)) {
                    // No response if there are no attack abilities in progress
                } else if (!InProgressAbilities.All(a => a is AttackAbility or MoveAbility)) {
                    // No response if there are any non-attack non-move abilities in progress
                } else if (InProgressAbilities.Where(a => a is AttackAbility).Cast<AttackAbility>()
                           .Any(a => a.AbilityParameters.Reaction)) {
                    // No response if any of the in-progress attack abilities are reactive attacks
                } else {
                    inProgressAbilitiesAllowResponse = true;
                }
            }
            if (!inProgressAbilitiesAllowResponse) return;
            
            // If the active attack is just targeting the current location, then it is a default attack rather than an 
            // attack move. So don't bother queueing it. 
            IAbility actualAttackMove = InProgressAbilities.FirstOrDefault(a => a is AttackAbility attackAbility && attackAbility.AbilityParameters.Destination != Location);
            
            // Attack-move to the target
            AbilityAssignmentManager.StartPerformingAbility(this, GetAbilityData<AttackAbilityData>(), new AttackAbilityParameters {
                Destination = sourceEntity.Location.Value,
                Reaction = true,
                ReactionTarget = sourceEntity
            }, false, true, true, false);
            
            if (actualAttackMove != null) {
                // Re-queue
                IAbility reactiveAttackAbility = InProgressAbilities.FirstOrDefault(a => a is AttackAbility attackAbility && attackAbility.AbilityParameters.Reaction);
                if (reactiveAttackAbility == null) {
                    Debug.LogWarning("We just created a targeted ability, but it is missing in the in-progress abilities list!");
                } else {
                    AbilityAssignmentManager.QueueAbility(this, actualAttackMove.AbilityData, actualAttackMove.BaseParameters, reactiveAttackAbility);
                }
            } else {
                // Since there will be no follow up attack queued, just set the target location to track this entity since that's all we will be doing
                SetTargetLocation(sourceEntity.Location.Value, sourceEntity, PathVisualizer.PathType.TargetAttack);
            }
        }
        
        #endregion
        #region Death
        
        /// <summary>
        /// Client event letting us know that we have finished being unregistered and are dying.
        ///
        /// There might be other clients that need this to be around still.
        /// So instead of destroying this, just disallow interaction.
        /// </summary>
        public void OnUnregistered(bool showDeathAnimation, bool selectFriendlyUnitAtLocation) {
            DisallowInteraction();
            
            if (selectFriendlyUnitAtLocation && GameManager.Instance.EntitySelectionManager.SelectedEntity == this && Location != null) {
                GridEntity entityToSelect = GameManager.Instance.GetEntitiesAtLocation(Location.Value)?.Entities.Select(e => e.Entity).FirstOrDefault(e => e.Team == Team && e != this);
                entityToSelect?.Select();
            }
            
            if (showDeathAnimation) {
                // When the view is done animating death, mark this client as ready to die so that the server knows when it can destroy this entity
                View.KillAnimationFinishedEvent += DeathStatusHandler.SetLocalClientReady;
            } else {
                // Skip animation, immediately mark as ready to die
                DeathStatusHandler.SetLocalClientReady();
            }

            _unregistered = true;
            UnregisteredEvent?.Invoke();
            if (showDeathAnimation) {
                KilledEvent?.Invoke();
            }
        }
        
        private void DisallowInteraction() {
            Interactable = false;
        }

        /// <summary>
        /// We have just detected that all clients are ready for this entity to be destroyed. Do that. 
        /// </summary>
        private void OnEntityReadyToDie() {
            CommandManager?.DestroyEntity(this);
        }
        
        public void ShowDropOffAnimation(Vector2Int carrierLocation, Vector2Int dropOffLocation) {
            if (!GameTypeTracker.Instance.GameIsNetworked) {
                // SP
                DoShowDropOffAnimation(carrierLocation, dropOffLocation);
            } else if (GameTypeTracker.Instance.HostForNetworkedGame) {
                // MP server. Show the animation locally and also make the RPC to show on clients. 
                DoShowDropOffAnimation(carrierLocation, dropOffLocation); 
                RpcShowDropOffAnimation(carrierLocation, dropOffLocation);
            }
            // Else MP client, do nothing
        }

        [ClientRpc]
        private void RpcShowDropOffAnimation(Vector2Int carrierLocation, Vector2Int dropOffLocation) {
            if (GameTypeTracker.Instance.HostForNetworkedGame) return;   // Don't show on the server since it was already shown locally there. 
            DoShowDropOffAnimation(carrierLocation, dropOffLocation);
        }

        private void DoShowDropOffAnimation(Vector2Int carrierLocation, Vector2Int dropOffLocation) {
            View.DoGenericDroppedOffAnimation(carrierLocation, dropOffLocation);
        }
        
        #endregion
        #region Fog of war

        private bool _hiddenByFoW;

        private void InitializeFoW() {
            TeamFogOfWarTracker tracker = GameManager.Instance.FogOfWarManager!.GetLocalTeamTracker();
            _hiddenByFoW = tracker != null && tracker.IsEntityHidden(this);
            if (tracker != null) {
                tracker.FoWUpdated += FogOfWarHiddenStatusChanged;
            }
        }

        public void UpdateFoWHiddenStatus(bool hidden) {
            if (_hiddenByFoW == hidden) return;
            if (DeadOrDying) return;
            DoUpdateFoWHiddenStatus(hidden);
        }
        
        private void DoUpdateFoWHiddenStatus(bool hidden) {
            _hiddenByFoW = hidden;
            FogOfWarHiddenStatusChangedEvent?.Invoke(hidden);
        }
        
        private void FogOfWarHiddenStatusChanged(List<TeamFogOfWarTracker.FoWCell> foWCells) {
            if (Location == null || DeadOrDying) return;
            foreach (TeamFogOfWarTracker.FoWCell cell in foWCells) {
                if (cell.Position == Location.Value) {
                    DoUpdateFoWHiddenStatus(cell.Hidden);
                    return;
                }
            }
        }

        #endregion
        #region Boosts

        public void RegisterBoost(GridEntity boostProvider, float boostAmount) {
            BoostRegistrations boosts = ActiveBoosts;
            boosts.Boosts.RemoveAll(b => b.Item1 == boostProvider);
            boosts.Boosts.Add((boostProvider, boostAmount));
            _activeBoostsField.UpdateValue(new NetworkableBoostRegistrationsValue(boosts));
        }

        public void UnRegisterBoost(GridEntity boostProvider) {
            BoostRegistrations boosts = ActiveBoosts;
            boosts.Boosts.RemoveAll(b => b.Item1 == boostProvider);
            _activeBoostsField.UpdateValue(new NetworkableBoostRegistrationsValue(boosts));
        }

        public bool ContainsBoost(GridEntity boostProvider) {
            return ActiveBoosts.Boosts.Any(b => b.Item1 == boostProvider);
        }
        
        private float GetTotalBoostAmount() {
            return ActiveBoosts.GetTotalBoostAmount();
        }
        
        #endregion
    }
}