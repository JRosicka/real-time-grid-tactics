using System.Collections.Generic;
using System.Linq;
using Gameplay.Config;
using Gameplay.Entities.Abilities;
using Gameplay.Grid;
using Gameplay.UI;
using UnityEngine;

namespace Gameplay.Entities {
    /// <summary>
    /// Logic for picking up, dropping off, and assessing capacity for entities.
    /// </summary>
    public static class EntityPickUpLogic {
        public static bool CanPickUp(GridEntity carrier, GridEntity passenger, out string whyNot) {
            whyNot = null;
            if (!carrier.IsActive()) return false;
            if (!passenger.IsActive()) return false;

            if (!EntityCanEverBePickedUp(passenger, carrier.Team)) return false;
            
            // Must have space
            int size = EntitySize(passenger);
            if (size > AvailableCapacity(carrier)) {
                whyNot = "Not enough capacity.";
                return false;
            }
            
            return true;
        }

        // Server method
        public static bool TryPickUp(GridEntity carrier, GridEntity passenger) {
            if (!CanPickUp(carrier, passenger, out string _)) return false;

            // Must be adjacent
            if (!CellDistanceLogic.Neighbors(carrier.Location!.Value).Contains(passenger.Location!.Value)) return false;

            carrier.PickUpEntity(passenger);
            GameManager.Instance.CommandManager.RemoveEntityFromGrid(passenger);

            passenger.SetTargetLocation(carrier.Location.Value, null, PathVisualizer.PathType.Move);
            
            return true;
        }

        public static bool CanDropOff(GridEntity carrier, GridEntity passenger, bool requireActive = true) {
            if (requireActive && !carrier.IsActive()) return false;
            if (passenger == null || passenger.Location != null || passenger.DeadOrDying) return false;   // passenger does not have a location
            
            // Carrier must be carrying the passenger
            if (!carrier.CarriedEntities.Contains(passenger)) return false;
            
            return true;
        }

        // Server method
        public static bool TryDropOff(GridEntity carrier, GridEntity passenger, Vector2Int location, bool ignoreCarrier, bool requireActive = true) {
            if (!CanDropOff(carrier, passenger, false)) return false;

            // The location must be open
            List<GridEntity> entitiesToIgnore = ignoreCarrier ? new List<GridEntity> {carrier} : null;
            if (!PathfinderService.CanEntityEnterCell(location, passenger.EntityData, passenger.Team, entitiesToIgnore)) return false;
            
            // Carrier must be in range
            if (carrier.Location!.Value != location && !CellDistanceLogic.Neighbors(carrier.Location!.Value).Contains(location)) return false;

            carrier.DropEntity(passenger);
            GameManager.Instance.CommandManager.PutEntityBackOnGrid(passenger, location);

            passenger.SetTargetLocation(location, null, PathVisualizer.PathType.Move);
            GameManager.Instance.AbilityAssignmentManager.AddAttackTime(passenger, passenger.EntityData.AddedAttackTimeWhenDroppedOff, false);
            
            return true;
        }

        private static bool EntityCanEverBePickedUp(GridEntity entity, GameTeam playerTeam) {
            if (entity == null) return false;
            if (playerTeam != entity.Team) return false;
            if (entity.EntityData.IsStructure) return false;
            if (entity.SiegeState != SiegeState.Unsieged) return false;
            
            return true;
        }

        private static int EntitySize(GridEntity entity) {
            if (!EntityCanEverBePickedUp(entity, entity.Team)) return 9999;
            if (entity.Tags.Contains(EntityTag.Massive)) return 2;
            return 1;
        }

        private static int AvailableCapacity(GridEntity entity) {
            int capacity = entity.CarryCapacity;
            int currentEncumbrance = entity.CarriedEntities.Sum(EntitySize);
            return capacity - currentEncumbrance;
        }
    }
}