using System.Collections.Generic;
using EFT;
using EFT.Interactive;
using SAIN.Components;
using UnityEngine;

namespace SAIN.SAINComponent.Classes.Mover;

public enum EDoorBlock
{
    None,
    Handled,
    Blocked,
}

public class DoorOpener : BotComponentClassBase
{
    public bool Interacting { get; private set; }

    public EInteractionType InteractionType { get; private set; }

    public DoorOpener(BotComponent sain)
        : base(sain)
    {
        TickRequirement = ESAINTickState.OnlyNoSleep;
    }

    private const float DOOR_UPDATE_INTERVAL = 0.5f;

    // Shared between all bots through the door link, so two bots can't flap one door.
    private const float SHARED_INTERACT_INTERVAL = 1.5f;
    private const float CLOSE_AFTER_OPEN_DELAY = 4f;

    private const float PATH_LOOKAHEAD = 2.5f;
    private const float DOORWAY_WIDEN = 0.2f;
    private const float SPHERECAST_RADIUS = 0.15f;
    private const float SPHERECAST_DISTANCE = 1.5f;

    private List<DoorDataStruct> _interactionDoors { get; } = [];
    private List<DoorDataStruct> _allDoors { get; } = [];
    public NavGraphVoxelSimple CurrentVoxel { get; private set; }

    public bool TryInteractWithDoor(EInteractionType interactionType, float time, DoorDataStruct data)
    {
        if (!InteractWithDoor(ref data, interactionType, time))
        {
#if DEBUG
            Logger.LogDebug($"[{Bot.name}]:[{data.Door.Id}] failed to interact with door");
#endif
            Clear();
            return false;
        }
        StoreDoor(data);
        Interacting = true;
        ActiveDoor = data;
        InteractionType = interactionType;
        _backOff = interactionType == EInteractionType.Close || IsDoorPullOpen(data, Bot.Position);
        float duration = interactionType == EInteractionType.Close ? 1f : (_backOff ? 1.25f : 0.6f);
        _doorInteractionEndTime = time + duration;
        Bot.Player.MovementContext.IgnoreInteractionCollision(data.Door.Collider, true);
        return true;
    }

    public DoorDataStruct GetActiveDoor()
    {
        return ActiveDoor;
    }

    /// <summary>
    /// Only ever selects a shut door the path goes through. Open doors are left alone here,
    /// they get closed from CheckBlockingDoor when the leaf really is stopping the bot.
    /// </summary>
    public bool SelectDoor(out EInteractionType interactionType, out DoorDataStruct currentDoor, IBotPathData pathData)
    {
        Vector3 botPosition = Bot.Position;
        float time = Time.time;

        if (Interacting)
        {
            if (_doorInteractionEndTime < time)
            {
                Clear();
                interactionType = EInteractionType.Open;
                currentDoor = default;
                return false;
            }
            interactionType = InteractionType;
            currentDoor = ActiveDoor;
            return true;
        }

        interactionType = EInteractionType.Open;
        SearchForDoors(botPosition, time);

        if (_interactionDoors.Count == 0)
        {
            currentDoor = ActiveDoor;
            return false;
        }

        CornerMoveData moveData = pathData.CurrentCornerMoveData;
        Vector3 moveDir = moveData.CornerDirectionFromBotNormal;
        BuildLookahead(botPosition, moveData, pathData, out Vector3 start, out Vector3 mid, out Vector3 end);

        Door doorAhead = null;
        if (
            Physics.SphereCast(
                botPosition + Vector3.up,
                SPHERECAST_RADIUS,
                moveDir,
                out RaycastHit hit,
                SPHERECAST_DISTANCE,
                LayersMaskController.PlayerStaticDoorMask
            )
        )
        {
            doorAhead = hit.collider.GetComponentInParent<Door>();
        }

        for (int i = 0; i < _interactionDoors.Count; i++)
        {
            DoorDataStruct data = _interactionDoors[i];
            if (data.Door.DoorState != EDoorState.Shut)
            {
                continue;
            }
            NavMeshDoorLink link = data.Link;
            if (!SharedTimeOk(link, time) || !SameFloor(botPosition, link))
            {
                continue;
            }
            if (PathCrossesDoorway(start, mid, end, link) || (doorAhead == data.Door && FacingDoorway(moveDir, link)))
            {
                currentDoor = data;
                return true;
            }
        }

        currentDoor = ActiveDoor;
        return false;
    }

    /// <summary>
    /// Called when the bot has stopped making progress. Opens or closes a door that is physically in the way.
    /// </summary>
    public EDoorBlock CheckBlockingDoor(IBotPathData pathData)
    {
        if (Interacting)
        {
            return EDoorBlock.Handled;
        }

        Vector3 botPosition = Bot.Position;
        CornerMoveData moveData = pathData.CurrentCornerMoveData;
        if (
            !Physics.SphereCast(
                botPosition + Vector3.up,
                0.2f,
                moveData.CornerDirectionFromBotNormal,
                out RaycastHit hit,
                1f,
                LayersMaskController.PlayerStaticDoorMask
            )
        )
        {
            return EDoorBlock.None;
        }

        Door door = hit.collider.GetComponentInParent<Door>();
        if (door == null)
        {
            return EDoorBlock.None;
        }

        int index = -1;
        for (int i = 0; i < _allDoors.Count; i++)
        {
            if (_allDoors[i].Door == door)
            {
                index = i;
                break;
            }
        }
        // Not a door we track (outside the current voxel, or a prop door): let the normal jump/vault/recalc handle it.
        if (index < 0)
        {
            return EDoorBlock.None;
        }

        float time = Time.time;
        DoorDataStruct data = _allDoors[index];
        if (!IsDoorOpenable(door) || !SharedTimeOk(data.Link, time))
        {
            return EDoorBlock.Blocked;
        }

        EInteractionType type;
        switch (door.DoorState)
        {
            case EDoorState.Shut:
                type = EInteractionType.Open;
                break;

            case EDoorState.Open:
                BuildLookahead(botPosition, moveData, pathData, out Vector3 start, out Vector3 mid, out Vector3 end);
                // Heading through the doorway, closing it would only make it worse.
                if (PathCrossesDoorway(start, mid, end, data.Link))
                {
                    return EDoorBlock.Blocked;
                }
                if (time < data.Link.LastOpenByBotTime + CLOSE_AFTER_OPEN_DELAY)
                {
                    return EDoorBlock.Blocked;
                }
                type = EInteractionType.Close;
                break;

            default:
                return EDoorBlock.Blocked;
        }

        return TryInteractWithDoor(type, time, data) ? EDoorBlock.Handled : EDoorBlock.Blocked;
    }

    /// <summary>
    /// Direction to step back while a door swings towards the bot. False means stand still.
    /// </summary>
    public bool GetBackOffDirection(out Vector3 direction)
    {
        direction = default;
        if (!Interacting || !_backOff || ActiveDoor.Link == null)
        {
            return false;
        }
        Vector3 from = InteractionType == EInteractionType.Close ? ActiveDoor.Link.MidClose : ActiveDoor.Link.MidOpen;
        direction = Bot.Position - from;
        direction.y = 0f;
        float sqrMag = direction.sqrMagnitude;
        return sqrMag > 0.01f && sqrMag < 1.5f * 1.5f;
    }

    private void Clear()
    {
        Bot.Player.MovementContext.IgnoreInteractionCollision(ActiveDoor.Door?.Collider, false);
        Interacting = false;
        _backOff = false;
        ActiveDoor = new();
        _doorInteractionEndTime = 0;
        InteractionType = EInteractionType.Open;
    }

    private void StoreDoor(DoorDataStruct data)
    {
        for (int i = 0; i < _allDoors.Count; i++)
        {
            if (_allDoors[i].Link == data.Link)
            {
                _allDoors[i] = data;
                return;
            }
        }
    }

    private void SearchForDoors(Vector3 botPosition, float time)
    {
        if (_nextDoorUpdateTime < time)
        {
            _nextDoorUpdateTime = time + DOOR_UPDATE_INTERVAL;
            BotOwner.AIData.SetPosToVoxel(botPosition);

            var lastVoxel = CurrentVoxel;
            CurrentVoxel = BotOwner.VoxelesPersonalData.CurVoxel;

            if (lastVoxel != CurrentVoxel)
            {
                _allDoors.Clear();
                if (CurrentVoxel != null)
                {
                    foreach (var link in CurrentVoxel.DoorLinks)
                    {
                        if (IsDoorOpenable(link.Door))
                        {
                            _allDoors.Add(new DoorDataStruct(link));
                        }
                    }
                }
            }

            _interactionDoors.Clear();
            for (int i = 0; i < _allDoors.Count; i++)
            {
                DoorDataStruct door = _allDoors[i];
                door.ManualUpdate(botPosition);
                if (door.InRangeToInteract(door.Door) && door.CanInteractByTime(time))
                {
                    _interactionDoors.Add(door);
                }
                _allDoors[i] = door;
            }
        }
    }

    private static void BuildLookahead(
        Vector3 botPosition,
        CornerMoveData moveData,
        IBotPathData pathData,
        out Vector3 start,
        out Vector3 mid,
        out Vector3 end
    )
    {
        Vector3 moveDir = moveData.CornerDirectionFromBotNormal;
        start = botPosition - moveDir * 0.3f;
        float cornerDist = moveData.Magnitude;
        if (cornerDist >= PATH_LOOKAHEAD)
        {
            mid = botPosition + moveDir * PATH_LOOKAHEAD;
            end = mid;
            return;
        }

        mid = botPosition + moveData.CornerDirectionFromBot;
        end = mid;
        int nextIndex = pathData.CurrentIndex + 1;
        if (nextIndex < pathData.PathCorners.Count)
        {
            Vector3 toNext = pathData.PathCorners[nextIndex].Position - mid;
            end = mid + Vector3.ClampMagnitude(toNext, PATH_LOOKAHEAD - cornerDist);
        }
    }

    // Open1 to Open2 is the leaf when shut, so it spans the doorway itself.
    private static bool PathCrossesDoorway(Vector3 start, Vector3 mid, Vector3 end, NavMeshDoorLink link)
    {
        Vector3 widen = (link.Open2 - link.Open1).normalized * DOORWAY_WIDEN;
        Vector3 a = link.Open1 - widen;
        Vector3 b = link.Open2 + widen;
        return SegmentsCrossXZ(start, mid, a, b) || SegmentsCrossXZ(mid, end, a, b) || SegmentsCrossXZ(start, end, a, b);
    }

    private static bool FacingDoorway(Vector3 moveDir, NavMeshDoorLink link)
    {
        Vector3 doorway = link.Open2 - link.Open1;
        Vector3 normal = new Vector3(-doorway.z, 0f, doorway.x).normalized;
        moveDir.y = 0f;
        return Mathf.Abs(Vector3.Dot(moveDir.normalized, normal)) > 0.35f;
    }

    private static bool SameFloor(Vector3 botPosition, NavMeshDoorLink link)
    {
        return Mathf.Abs(botPosition.y + 1f - link.Open1.y) < 1.5f;
    }

    private static bool SharedTimeOk(NavMeshDoorLink link, float time)
    {
        return time > link.LastInteractByBotTime + SHARED_INTERACT_INTERVAL;
    }

    private static float CrossXZ(Vector3 o, Vector3 p, Vector3 q)
    {
        return (p.x - o.x) * (q.z - o.z) - (p.z - o.z) * (q.x - o.x);
    }

    private static bool SegmentsCrossXZ(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        return CrossXZ(c, d, a) * CrossXZ(c, d, b) < 0f && CrossXZ(a, b, c) * CrossXZ(a, b, d) < 0f;
    }

    private static bool IsDoorOpenable(Door door)
    {
        return door != null && door.enabled && door.gameObject.activeInHierarchy && door.Operatable;
    }

    private float _nextDoorUpdateTime;

    private bool InteractWithDoor(ref DoorDataStruct data, EInteractionType type, float time)
    {
        if (data.Door == null)
        {
            return false;
        }

        EDoorState state = data.Door.DoorState;
        if (state != EDoorState.Shut && state != EDoorState.Open)
        {
            return false;
        }

        Player.MovementContext.ResetCanUsePropState();
        var interactionResult = Door.Interact(Player, type);
        if (!interactionResult.Succeeded)
        {
            return false;
        }

        data.LastInteractTime = time;
        data.Link.LastInteractByBotTime = time;
        if (type == EInteractionType.Close)
        {
            data.LastCloseTime = time;
        }
        else
        {
            data.LastOpenTime = time;
            data.Link.LastOpenByBotTime = time;
        }

        switch (type)
        {
            case EInteractionType.Breach:
                Player.StartInteraction(data.Door, interactionResult.Value, null);
                break;

            default:
                Player.ExecuteInteraction(data.Door, interactionResult.Value);
                break;
        }
        return true;
    }

    public bool ShallKickOpen(Door door, EInteractionType Etype)
    {
        if (Etype != EInteractionType.Open)
        {
            return false;
        }
        if (!WantToKick())
        {
            return false;
        }
        var breakInParameters = door.GetBreakInParameters(Bot.Position);
        return door.BreachSuccessRoll(breakInParameters.InteractionPosition);
    }

    private bool WantToKick()
    {
        var enemy = Bot.GoalEnemy;
        if (enemy != null)
        {
            if (Bot.Info.PersonalitySettings.General.KickOpenAllDoors)
            {
                return true;
            }
            if (BotOwner.Memory.IsUnderFire)
            {
                return true;
            }
            float? timeSinceSeen = enemy.TimeSinceSeen;
            if (timeSinceSeen != null)
            {
                if (timeSinceSeen.Value < 3f)
                {
                    return true;
                }
                if (timeSinceSeen.Value < 5f && enemy.InLineOfSight)
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// True when the door swings towards the bot. MidClose is where the leaf rests when open.
    /// </summary>
    public static bool IsDoorPullOpen(DoorDataStruct doorData, Vector3 botPosition)
    {
        NavMeshDoorLink link = doorData.Link;
        float botSide = CrossXZ(link.Open1, link.Open2, botPosition);
        float leafSide = CrossXZ(link.Open1, link.Open2, link.MidClose);
        return botSide * leafSide > 0f;
    }

    public DoorDataStruct ActiveDoor = new();
    private float _doorInteractionEndTime;
    private bool _backOff;
}
