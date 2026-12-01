using System;
using System.Collections.Generic;
using System.Linq;
using Audio;
using Gameplay.Config;
using Gameplay.Config.Abilities;
using Gameplay.Entities;
using Gameplay.Grid;
using Gameplay.Managers;
using Gameplay.UI;
using Scenes;
using UnityEngine;

/// <summary>
/// Handles selecting and keeping track of entities and abilities
/// </summary>
public class EntitySelectionManager {
    /// <summary>
    /// The central location where we store which entity is selected
    /// </summary>
    public GridEntity SelectedEntity { get; private set; }
    public event Action SelectedEntityMoved;
    private Vector2Int? _selectedEntityCurrentLocation;
    
    private ITargetableAbilityData _selectedTargetableAbility;
    /// <summary>
    /// Arbitrary data passed along when an <see cref="ITargetableAbilityData"/> is selected
    /// </summary>
    private System.Object _targetData;

    private TeamFogOfWarTracker _localTeamFowTracker;

    private readonly GameManager _gameManager;
    private SelectionInterface SelectionInterface => _gameManager.SelectionInterface;
    private GridController GridController => _gameManager.GridController;
    private PathfinderService PathfinderService => _gameManager.PathfinderService;

    public EntitySelectionManager(GameManager gameManager) {
        _gameManager = gameManager;
        if (_gameManager.GameSetupManager.GameRunning && GameTypeTracker.Instance.RealGame) {
            RegisterEvents();
        } else {
            gameManager.GameSetupManager.GameRunningEvent += RegisterEvents;
        }
    }

    private void RegisterEvents() {
        _gameManager.CommandManager.EntityCollectionChangedEvent += EntityCollectionChanged;
        _gameManager.EntityLockTracker.LockStatusChanged += LockStatusChanged;
        IGamePlayer player = GameManager.Instance.GetPlayerForTeam(GameManager.Instance.LocalTeam);
        if (player != null) {
            player.OwnedPurchasablesController.OwnedPurchasablesChangedEvent += OwnedPurchasablesChanged;
        }

        if (_gameManager.FogOfWarManager == null) {
            _gameManager.FogOfWarInitialized += InitializeFoW;
        } else {
            InitializeFoW();
        }
    }

    private void InitializeFoW() {
        _localTeamFowTracker = _gameManager.FogOfWarManager!.GetLocalTeamTracker();
        foreach (TeamFogOfWarTracker tracker in _gameManager.FogOfWarManager.GetObservableTrackers()) {
            tracker.FoWUpdated += FogOfWarChanged;
        }
    }

    #region Entity Selection
    
    public void SelectEntity(GridEntity entity) {
        if (SelectedEntity != null) {
            // Unregister the un-registration event for the previously selected entity
            SelectedEntity.TargetLocationLogic.ValueChanged -= TryVisualizePath;
            SelectedEntity.EntityMovedClientEvent -= DeselectEntityIfHidden;
            SelectedEntity.UnregisteredEvent -= DeselectEntity;
            SelectedEntity.Deselect();
        }
        GridController.UnTrackEntity(SelectedEntity);

        if (entity != SelectedEntity) {
            DeselectTargetableAbility();
        }
        
        SelectedEntity = entity;
        _selectedEntityCurrentLocation = entity == null ? null : entity.Location;
        SelectionInterface.UpdateSelectedEntity(entity);
        GridController.TrackEntity(entity);

        if (entity != null) {
            TryVisualizePath(null, entity.TargetLocationLogic.Value, null);
            entity.TargetLocationLogic.ValueChanged += TryVisualizePath;
            entity.EntityMovedClientEvent += DeselectEntityIfHidden;
            entity.UnregisteredEvent += DeselectEntity;
        } else {
            GridController.ClearPath(false);
        }
    }

    /// <summary>
    /// Select whatever entity is at the given cell, otherwise select the cell itself. Cycle through the multiple
    /// choices with subsequent calls.
    /// </summary>
    public void SelectCell(Vector2Int cell) {
        GridEntity lastSelectedEntity = SelectedEntity;
        DeselectEntity();

        GridEntityCollection.PositionedGridEntityCollection eligibleEntities = _gameManager.GetEntitiesAtLocation(cell)?.Clone();

        if (eligibleEntities == null) {
            // There are no entities at this location. Select the cell itself
            SelectCellTerrain(cell);
        } else {
            // First remove any ineligible entities due to FoW
            if (_localTeamFowTracker != null) {
                bool hiddenByFoW = _localTeamFowTracker.IsLocationHidden(cell);
                if (hiddenByFoW) {
                    for (int i = eligibleEntities.Entities.Count - 1; i >= 0; i--) {
                        GridEntity entity = eligibleEntities.Entities[i].Entity;
                        if (!entity.EntityData.SelectableInFoW) {
                            eligibleEntities.Entities.RemoveAt(i);
                        }
                    }
                }
            }
            
            // Next remove any ineligible entities due to there being corresponding hiding entities also present
            for (int i = eligibleEntities.Entities.Count - 1; i >= 0; i--) {
                EntityData entityData = eligibleEntities.Entities[i].Entity.EntityData;
                if (eligibleEntities.Entities.Select(e => e.Entity.EntityData)
                                            .Where(otherEntityData => otherEntityData != entityData)
                                            .Any(otherEntityData => otherEntityData.ResourceThatThisCanExtract == entityData)) {
                    // This is a resource entity that shares a cell with an extractor that extracts it (and we already 
                    // know that the player can see that extractor since we previously removed entities hidden by FoW)
                    eligibleEntities.Entities.RemoveAt(i);
                }
            }

            if (eligibleEntities.Entities.Count == 0) {
                // No entities remaining after removals. Select the cell.
                SelectCellTerrain(cell);
            } else {
                // Select the top entity, or the next entity if we are already selecting an entity at this location
                GridEntityCollection.OrderedGridEntity orderedEntity = eligibleEntities.Entities.FirstOrDefault(c => c.Entity == lastSelectedEntity);
                if (orderedEntity == null) {
                    eligibleEntities.GetTopEntity().Entity.Select();
                } else {
                    GridEntity nextEntity = eligibleEntities.GetEntityAfter(orderedEntity)?.Entity;
                    if (nextEntity != null) {
                        nextEntity.Select();
                    }
                }
            }
        }
    }

    /// <summary>
    /// Try selecting the cell
    /// </summary>
    private void SelectCellTerrain(Vector2Int cell) {
        GameplayTile tile = GridController.GridData.GetCell(cell).Tile;
        if (!tile.Selectable) return;
        
        SelectionInterface.UpdateSelectedTerrain(tile);
    }

    public void TryInteractWithCell(Vector2Int cell) {
        if (SelectedEntity == null) return;
        SelectedEntity.InteractWithCell(cell);
    }

    private void DeselectEntity() {
        if (SelectedEntity == null) return;
        SelectEntity(null);
    }

    private void DeselectEntityIfHidden() {
        if (SelectedEntity == null) return;
        if (SelectedEntity.EntityData.SelectableInFoW) return;
        if (_localTeamFowTracker == null) return;   // Only set if we are limited in vision, i.e. if not a spectator
        if (_localTeamFowTracker.IsEntityHidden(SelectedEntity)) {
            DeselectEntity();
        }
    }

    private void EntityCollectionChanged() {
        UpdateSelectedEntity();
        if (_selectedTargetableAbility != null && SelectedEntity != null) {
            // TODO I don't like that we do this every time an entity spawns/despawns/moves. That's a lot of calculating,
            // especially for expensive calculations like the charge ability selection. 
            _selectedTargetableAbility.RecalculateTargetableAbilitySelection(SelectedEntity, _targetData);
        }
    }

    private void FogOfWarChanged(List<TeamFogOfWarTracker.FoWCell> foWCells) {
        DeselectEntityIfHidden();
        
        // TODO this can potentially go away if we make the change to update entity collections client-side, since FoW updates happen before the collection changed event
        EntityCollectionChanged();
    }

    private void LockStatusChanged(GameTeam ownerTeam) {
        if (ownerTeam != GameManager.Instance.LocalTeam) return;
        EntityCollectionChanged();
    }

    private void UpdateSelectedEntity() {
        if (SelectedEntity == null) return;
        if (!_gameManager.CommandManager.EntityCollection.IsEntityOnGrid(SelectedEntity)) return;
        // Update the path if necessary
        TryVisualizePath(null, SelectedEntity.TargetLocationLogic.Value, null);

        // Update the location if necessary
        if (SelectedEntity.Location == _selectedEntityCurrentLocation) return; 
        _selectedEntityCurrentLocation = SelectedEntity.Location;
        SelectedEntityMoved?.Invoke();
    }

    #endregion
    
    #region Targetable Abilities
    
    public void SelectTargetableAbility(ITargetableAbilityData abilityData, GameTeam selectorTeam, object data) {
        _selectedTargetableAbility = abilityData;
        _targetData = data;
        GridController.SetTargetedIcon(abilityData.CreateIconForTargetedCell(selectorTeam, data));
    }

    /// <returns>True if there was actually a selected targetable ability that gets canceled, otherwise false</returns>
    public bool DeselectTargetableAbility() {
        bool targetableAbilityWasSelected = _selectedTargetableAbility != null;
        if (targetableAbilityWasSelected) {
            _selectedTargetableAbility.Deselect(SelectedEntity);
            GameManager.Instance.GridIconDisplayer.DisplayOverHoveredCell(_selectedTargetableAbility, null);
        }
        _selectedTargetableAbility = null;
        _targetData = null;
        GridController.ClearTargetedIcon();
        SelectionInterface.DeselectActiveAbility();
        ClearSelectableTiles();
        return targetableAbilityWasSelected;
    }

    public bool IsTargetableAbilitySelected() {
        return _selectedTargetableAbility != null;
    }

    private void ClearSelectableTiles() {
        GridController.UpdateSelectableCells(null, false, false, SelectedEntity);
    }

    public void HoverOverCell(Vector2Int cell) {
        _selectedTargetableAbility?.UpdateHoveredCell(SelectedEntity, cell);
    }

    public void HoverOverVertex(HashSet<Vector2Int> cellsAroundHoveredVertex) {
        _selectedTargetableAbility?.UpdateHoveredVertex(SelectedEntity, cellsAroundHoveredVertex);
    }

    public void StopHovering() {
        _selectedTargetableAbility?.UpdateHoveredCell(SelectedEntity, null);
        _selectedTargetableAbility?.UpdateHoveredVertex(SelectedEntity, null);
    }

    public void OwnedPurchasablesChanged() {
        _selectedTargetableAbility?.OwnedPurchasablesChanged(SelectedEntity);
    }

    /// <summary>
    /// Use the selected targetable ability if we have one and can use it at the selected cell.
    /// <returns>True if we have a targetable ability selected and have attempted to use it, otherwise False.</returns>
    /// </summary>
    public bool TryUseTargetableAbility(Vector2Int clickedCell, bool rightClick) {
        if (_selectedTargetableAbility == null) return false;
        
        if (rightClick) {
            // If enabled in the settings, allow for executing targetable commands with right click
            bool allowRightClickTargetCommands = PlayerPrefs.GetInt(PlayerPrefsKeys.TargetCommandBehaviorKey, 0) == 1
                                                 || _selectedTargetableAbility.DefaultAllowableClicks.Contains(MouseClick.Right);
            if (!allowRightClickTargetCommands) return false;
        } else {
            bool allowLeftClickTargetCommands = _selectedTargetableAbility.DefaultAllowableClicks.Contains(MouseClick.Left);
            if (!allowLeftClickTargetCommands) return false;
        }

        if (!_selectedTargetableAbility.CanTargetCell(clickedCell, SelectedEntity, _gameManager.LocalTeam, _targetData, out string whyNot)) {
            // We clicked on a cell that the ability cannot be used on. Deselect the ability. 
            string alertString = $"Cannot {_selectedTargetableAbility.AbilityVerb} there.";
            if (!string.IsNullOrEmpty(whyNot)) {
                alertString += $" {whyNot}";
            }
            GameManager.Instance.AlertTextDisplayer.DisplayAlert(alertString);
            GameAudio.Instance.InvalidSound();
            GameAudio.Instance.InvalidAbilitySound(_selectedTargetableAbility);
            
            if (_selectedTargetableAbility.DeselectAfterAttempt) {
                DeselectTargetableAbility();
            }
            return true;
        }

        GameAudio.Instance.AbilityTargetedSound(_selectedTargetableAbility);
        
        _gameManager.AbilityAssignmentManager.CancelAllAbilities(SelectedEntity, true);

        // TODO maybe move everything under here in this method to some other class, if things get more complicated
        if (_selectedTargetableAbility.MoveToTargetCellFirst && SelectedEntity.Location != clickedCell) {
            // We need to move to the clicked cell first
            // TODO if an ability has a range, like an attack, find a path to the nearest place in range. We only want to 
            // refrain from doing the targetable ability if it actually matters if the entity can move to the target. Not 
            // sure how best to handle that. 
            if (!SelectedEntity.TryMoveToCell(clickedCell, false, true, false)) {
                // We failed to move to the destination, so don't do the targetable ability
                return true;
            }
        }

        // This targetable ability will get performed
        _selectedTargetableAbility.DoTargetableAbility(clickedCell, SelectedEntity, _gameManager.LocalTeam, _targetData);
        if (_selectedTargetableAbility.DeselectAfterAttempt) {
            DeselectTargetableAbility();
        }
        return true;
    }
    
    #endregion

    private void TryVisualizePath(INetworkableFieldValue oldValue, INetworkableFieldValue newValue, object metadata) {
        if (SelectedEntity == null) return;
        if (!_gameManager.CommandManager.EntityCollection.IsEntityOnGrid(SelectedEntity)) return; // May be in the middle of getting unregistered
        if (!SelectedEntity.CanMoveOrRally && !SelectedEntity.TargetLocationLogicValue.CanRally) return;
        if (SelectedEntity.InteractBehavior is not { AllowedToSeeMiscInfo: true }) return;
        
        // Need to get the FoW tracker for the entity's team since its might have a different perception of the best
        // path than what the actual best path is
        TeamFogOfWarTracker fowTracker = _gameManager.FogOfWarManager!.GetTracker(SelectedEntity.Team);
        
        TargetLocationLogic targetLocationLogic = (TargetLocationLogic)newValue;
        int range = targetLocationLogic.PathType == PathVisualizer.PathType.TargetAttack && targetLocationLogic.TargetEntity != null ? SelectedEntity.Range : 0;
        PathfinderService.Path path = PathfinderService.FindPath(SelectedEntity, targetLocationLogic.CurrentTarget, range, fowTracker);
        
        GridController.VisualizePath(path, targetLocationLogic.PathType, targetLocationLogic.CurrentTarget, 
            targetLocationLogic.HidePathDestination, fowTracker, false, SelectedEntity.EntityData.PathfindingConfig, SelectedEntity.SiegeState != SiegeState.Unsieged);
    }
}