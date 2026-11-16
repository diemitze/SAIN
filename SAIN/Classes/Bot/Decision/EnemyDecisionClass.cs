using System.Text;
using EFT;
using SAIN.Components;
using SAIN.Models.Enums;
using SAIN.Preset.Shared.Enums;
using SAIN.Preset.Shared.GlobalSettings.Categories.General;
using SAIN.Preset.Shared.Models.Enums;
using SAIN.SAINComponent.Classes.EnemyClasses;
using SAIN.SAINComponent.Classes.Search;
using UnityEngine;
using UnityEngine.AI;

namespace SAIN.SAINComponent.Classes.Decision;

public class EnemyDecisionClass : BotBase
{
    private static readonly float RushEnemyMaxPathDistance = 10f;
    private static readonly float RushEnemyMaxPathDistanceSprint = 20f;
    private static readonly float RushEnemyLowAmmoRatio = 0.5f;
    private const float FREEZE_MAX_DISTANCE = 70;
    private const float FREEZE_MIN_TIMESINCESEEN = 240f;
    private const float FREEZE_MAX_TIMESINCEHEARD = 80f;
    private const float MOVE_TO_ENGAGE_MAX_TIME_SINCE_KNOWN = 60f;

    public SearchReasonsStruct DebugSearchReasons { get; private set; }
    public float FrozenDuration { get; private set; }
    public float TimeToUnfreeze { get; private set; }
    public StringBuilder DecisionReasons { get; } = new StringBuilder();
    public bool ShiftCoverComplete { get; set; }
    public bool? DebugShallSearch { get; set; }

    public Vector3? FiringPosition
    {
        get { return _firingPositionFinder.Position; }
    }

    public EnemyDecisionClass(BotComponent sain)
        : base(sain)
    {
        _firingPositionFinder = new FiringPositionFinder(sain);
    }

    private readonly FiringPositionFinder _firingPositionFinder;

    public bool GetDecision(out ECombatDecision result, Enemy enemy, EnemyList knownEnemies)
    {
        if (enemy == null)
        {
            result = ECombatDecision.None;
            return false;
        }
#if DEBUG
        if (SAINPlugin.DebugMode)
        {
            DecisionReasons.Clear();
        }
#endif

        BotWeaponManager weaponManager = BotOwner.WeaponManager;
        if (weaponManager == null || !weaponManager.HaveBullets || weaponManager.Reload.Reloading)
        {
            result = ECombatDecision.Retreat;
            return true;
        }

        string reason = string.Empty;
#if DEBUG
        if (SAINPlugin.DebugMode)
        {
            DecisionReasons.AppendLine($"1. I've Got Bullets.");
        }
#endif

        bool canTakeAggressiveAction = CanBeAggressive(ref reason);
#if DEBUG
        if (SAINPlugin.DebugMode)
        {
            DecisionReasons.AppendLine($"2. CanTakeAggroActions?: [{canTakeAggressiveAction}, {reason}]");
        }
#endif

        bool shallStationary = shallUseStationaryWeapon(enemy, canTakeAggressiveAction, out reason);
#if DEBUG
        if (SAINPlugin.DebugMode)
        {
            DecisionReasons.AppendLine($"2a. Shall Use Stationary: [{shallStationary}, {reason}]");
        }
#endif
        if (shallStationary)
        {
            result = ECombatDecision.UseStationaryWeapon;
            return true;
        }

        bool shallShoot = shallStandAndShoot(enemy, out reason, knownEnemies);
#if DEBUG
        if (SAINPlugin.DebugMode)
        {
            DecisionReasons.AppendLine($"2. Shall Shoot: [{shallShoot}, {reason}]");
        }
#endif
        if (shallShoot)
        {
            if (Bot.Decision.CurrentCombatDecision != ECombatDecision.StandAndShoot)
            {
                Bot.Info.CalcHoldGroundDelay();
            }
            result = ECombatDecision.StandAndShoot;
            return true;
        }
        bool shallShootDistant = shallShootDistantEnemy(enemy, out reason);
#if DEBUG
        if (SAINPlugin.DebugMode)
        {
            DecisionReasons.AppendLine($"3. Shall Shoot Distant: [{shallShootDistant}, {reason}]");
        }
#endif
        if (shallShootDistant)
        {
            result = ECombatDecision.ShootDistantEnemy;
            return true;
        }

        if (canTakeAggressiveAction)
        {
            bool shallRush = shallRushEnemy(enemy, out reason);
#if DEBUG
            if (SAINPlugin.DebugMode)
            {
                DecisionReasons.AppendLine($"4. Shall Rush: [{shallRush}, {reason}]");
            }
#endif
            if (shallRush)
            {
                result = ECombatDecision.RushEnemy;
                return true;
            }

            bool shallThrowNade = shallThrowGrenade(enemy, out reason);
#if DEBUG
            if (SAINPlugin.DebugMode)
            {
                DecisionReasons.AppendLine($"5. Shall Throw Nade: [{shallThrowNade}, {reason}]");
            }
#endif
            if (shallThrowNade)
            {
                result = ECombatDecision.ThrowGrenade;
                return true;
            }

            bool moveToEngage = ShallMoveToEngage(enemy, out reason);
#if DEBUG
            if (SAINPlugin.DebugMode)
            {
                DecisionReasons.AppendLine($"6. Shall Move To Engage: [{moveToEngage}, {reason}]");
            }
#endif
            if (moveToEngage)
            {
                result = ECombatDecision.MoveToEngage;
                return true;
            }

            bool search = shallSearch(enemy, out reason);
#if DEBUG
            if (SAINPlugin.DebugMode)
            {
                DecisionReasons.AppendLine($"6. Shall Search: [{search}, {reason}]");
            }
#endif
            if (search)
            {
                if (Bot.Decision.CurrentCombatDecision != ECombatDecision.Search)
                {
                    enemy.Status.NumberOfSearchesStarted++;
                }
                result = ECombatDecision.Search;
                return true;
            }
        }

        bool freeze = shallFreezeAndWait(enemy, out reason);
#if DEBUG
        if (SAINPlugin.DebugMode)
        {
            DecisionReasons.AppendLine($"7. Shall Freeze: [{freeze}, {reason}]");
        }
#endif
        if (freeze)
        {
            result = ECombatDecision.Freeze;
            return true;
        }

        bool shift = shallShiftCover(enemy, out reason);
#if DEBUG
        if (SAINPlugin.DebugMode)
        {
            DecisionReasons.AppendLine($"8. Shall Shift Cover: [{shift}, {reason}]");
        }
#endif
        if (shift)
        {
            result = ECombatDecision.ShiftCover;
            return true;
        }

#if DEBUG
        if (SAINPlugin.DebugMode)
        {
            DecisionReasons.AppendLine($"8. Seek Cover: [{true}, {Bot.Cover.CoverSeekingState}]");
        }
#endif
        result = ECombatDecision.SeekCover;
        return true;
    }

    private bool CanBeAggressive(ref string reason)
    {
        bool canTakeAggressiveAction = true;
        var suppState = Bot.Suppression.CurrentState;
        switch (suppState)
        {
            case ESuppressionState.Extreme:
            case ESuppressionState.Heavy:
                canTakeAggressiveAction = false;
#if DEBUG
                reason = $"Suppressed [{suppState}]";
#endif
                break;

            default:
                break;
        }

        return canTakeAggressiveAction;
    }

    private bool shallFreezeAndWait(Enemy enemy, out string reason)
    {
        if (Bot.Info.PersonalitySettings.Search.HeardFromPeaceBehavior != EHeardFromPeaceBehavior.Freeze)
        {
            reason = "wontFreeze";
            return false;
        }
        if (!enemy.Hearing.EnemyHeardFromPeace)
        {
            reason = "notHeardFromPeace";
            return false;
        }
        if (!Bot.Memory.Location.IsIndoors)
        {
            reason = "outside";
            return false;
        }
        if (enemy.Seen && enemy.TimeSinceSeen < FREEZE_MIN_TIMESINCESEEN)
        {
            reason = "seenRecent";
            return false;
        }
        if (enemy.TimeSinceLastKnownUpdated > FREEZE_MAX_TIMESINCEHEARD)
        {
            reason = "haventHeard";
            return false;
        }
        if (enemy.KnownPlaces.BotDistanceFromLastKnown > FREEZE_MAX_DISTANCE)
        {
            reason = "tooFar";
            return false;
        }

        if (Bot.Decision.CurrentCombatDecision != ECombatDecision.Freeze)
        {
            float timeToFreeze = UnityEngine.Random.Range(10f, 120f) / Bot.Info.AggressionMultiplier;
            FrozenDuration = timeToFreeze;
            TimeToUnfreeze = Time.time + timeToFreeze;
        }

        if (TimeToUnfreeze < Time.time)
        {
            reason = "frozenTooLong";
            return false;
        }
        reason = "timeForFreeze";
        return true;
    }

    private float _stationaryLingerUntil;

    private bool shallUseStationaryWeapon(Enemy enemy, bool canBeAggressive, out string reason)
    {
        if (!SAINPlugin.StationaryEnabled.Value)
        {
            reason = "disabled";
            return false;
        }
        var stationary = BotOwner.WeaponManager?.Stationary;
        if (stationary == null)
        {
            reason = "noStationaryData";
            return false;
        }

        if (stationary.Taken)
        {
            // Vanilla reports a decision while the target is in the gun's arc.
            if (stationary.GetCurrentDecision().HasValue)
            {
                _stationaryLingerUntil = Time.time + SAINPlugin.StationaryLingerTime.Value;
                reason = "manningStationary";
                return true;
            }
            // Stay trained on the spot for a while so ducking behind cover for a second doesn't clear the gun.
            if (Time.time < _stationaryLingerUntil)
            {
                reason = "lingeringOnStationary";
                return true;
            }
            reason = "leaveStationary";
            return false;
        }

        // Keep walking to a gun we already committed to, unless the walk stalls or the enemy closed in.
        if (Bot.Decision.CurrentCombatDecision == ECombatDecision.UseStationaryWeapon && stationary.CurLink?.Weapon != null)
        {
            if (
                Time.time - _stationaryCommitTime < STATIONARY_MAX_WALK_TIME
                && enemy.RealDistance >= SAINPlugin.StationaryMinEnemyDistance.Value
            )
            {
                reason = "goingToStationary";
                return true;
            }
            _stationaryRetryAfter = Time.time + STATIONARY_RETRY_COOLDOWN;
            SAIN.Layers.Combat.Solo.UseStationaryAction.ReleaseUntakenGun(stationary);
            reason = "gaveUpOnStationary";
            return false;
        }

        if (Time.time < _stationaryRetryAfter)
        {
            reason = "stationaryCooldown";
            return false;
        }

        if (!canBeAggressive)
        {
            reason = "notAggressive";
            return false;
        }
        if (enemy.RealDistance < SAINPlugin.StationaryMinEnemyDistance.Value)
        {
            reason = "enemyTooClose";
            return false;
        }

        if (SAINPlugin.StationaryForceCanUse.Value)
        {
            var cover = BotOwner.Settings?.FileSettings?.Cover;
            if (cover != null)
            {
                cover.STATIONARY_CAN_USE = true;
            }
        }

        // Vanilla finder: a free, reachable gun with ammo whose arc covers the enemy.
        var link = stationary.CheckWantTakeStationary(SAINPlugin.StationaryMaxSearchDistance.Value, false, 0f, false);
        if (link == null)
        {
            reason = "noMountAvailable";
            return false;
        }
        _stationaryCommitTime = Time.time;
        reason = "takeMount";
        return true;
    }

    private const float STATIONARY_MAX_WALK_TIME = 25f;
    private const float STATIONARY_RETRY_COOLDOWN = 20f;
    private float _stationaryCommitTime;
    private float _stationaryRetryAfter;

    private bool shallThrowGrenade(Enemy enemy, out string reason)
    {
        return Bot.Grenade.GrenadeThrowDecider.GetDecision(enemy, out reason);
    }

    private bool shallRushEnemy(Enemy enemy, out string reason)
    {
        var health = Bot.Memory.Health.HealthStatus;
        if (health == ETagStatus.Dying)
        {
            reason = "imDying";
            return false;
        }
        if (enemy.Path.PathToEnemyStatus != UnityEngine.AI.NavMeshPathStatus.PathComplete)
        {
            reason = "incompletePath";
            return false;
        }
        if (Bot.Decision.SelfActionDecisions.LowOnAmmo(RushEnemyLowAmmoRatio))
        {
            reason = "lowAmmo";
            return false;
        }
        if (!checkInRangeForRush(enemy))
        {
            reason = "outOfRange";
            return false;
        }
        if (
            enemy.Hearing.EnemyHeardFromPeace
            && Bot.Info.PersonalitySettings.Search.HeardFromPeaceBehavior == EHeardFromPeaceBehavior.Charge
        )
        {
            reason = "heardFromPeaceCharge";
            return true;
        }
        if (!Bot.Info.PersonalitySettings.Rush.CanRushEnemyReloadHeal)
        {
            reason = "cantRush";
            return false;
        }

        if (enemy.Status.VulnerableAction != EEnemyAction.None)
        {
            reason = "enemyVulnerable";
            return true;
        }
        ETagStatus enemyHealth = enemy.EnemyPlayer.HealthStatus;
        if (enemyHealth == ETagStatus.Dying)
        {
            reason = "enemyHurtBad";
            return true;
        }
        if (enemyHealth == ETagStatus.BadlyInjured && enemy.EnemyPlayer.IsInPronePose)
        {
            reason = "enemyHurtAndProne";
            return true;
        }
        reason = "notGoodTimeTo";
        return false;
    }

    private bool checkInRangeForRush(Enemy enemy)
    {
        EEnemyAction vulnerableAction = enemy.Status.VulnerableAction;
        float modifier = vulnerableAction == EEnemyAction.UsingSurgery ? 2f : 1f;
        if (enemy.Path.PathLength < RushEnemyMaxPathDistance * modifier)
        {
            return true;
        }
        if (enemy.Path.PathLength < RushEnemyMaxPathDistanceSprint * modifier && BotOwner.CanSprintPlayer)
        {
            return true;
        }
        return false;
    }

    private bool shallShiftCover(Enemy enemy, out string reason)
    {
        if (Bot.Info.PersonalitySettings.Cover.CanShiftCoverPosition == false)
        {
            reason = "cantShift";
            return false;
        }
        if (Bot.Suppression.IsSuppressed)
        {
            reason = "suppressed";
            return false;
        }

        if (ContinueShiftCover())
        {
            reason = "continueShift";
            return true;
        }

        if (
            Bot.Cover.CoverInUse != null
            && Bot.Info.PersonalitySettings.Cover.CanShiftCoverPosition
            && Bot.Decision.TimeSinceChangeDecision > ShiftCoverChangeDecisionTime
            && TimeForNewShift < Time.time
        )
        {
            if (enemy != null)
            {
                if (enemy.Seen && !enemy.IsVisible && enemy.TimeSinceSeen > ShiftCoverTimeSinceSeen)
                {
                    TimeForNewShift = Time.time + ShiftCoverNewCoverTime;
                    ShiftResetTimer = Time.time + ShiftCoverResetTime;
                    reason = "enemyNotSeen";
                    return true;
                }
                if (!enemy.Seen && enemy.KnownPlaces.TimeSinceLastKnownUpdated > ShiftCoverTimeSinceEnemyCreated)
                {
                    TimeForNewShift = Time.time + ShiftCoverNewCoverTime;
                    ShiftResetTimer = Time.time + ShiftCoverResetTime;
                    reason = "lastKnownNotUpdated";
                    return true;
                }
            }
            if (enemy == null && Bot.Decision.TimeSinceChangeDecision > ShiftCoverNoEnemyResetTime)
            {
                TimeForNewShift = Time.time + ShiftCoverNewCoverTime;
                ShiftResetTimer = Time.time + ShiftCoverResetTime;
                reason = "timeDecisionMade";
                return true;
            }
        }

        reason = "dontWantTo";
        ShiftResetTimer = -1f;
        return false;
    }

    private bool ContinueShiftCover()
    {
        var CurrentDecision = Bot.Decision.CurrentCombatDecision;
        if (CurrentDecision == ECombatDecision.ShiftCover)
        {
            if (ShiftResetTimer > 0f && ShiftResetTimer < Time.time)
            {
                ShiftResetTimer = -1f;
                return false;
            }
            if (!Bot.Mover.Moving)
            {
                return false;
            }
            if (!ShiftCoverComplete)
            {
                return true;
            }
        }
        return false;
    }

    private bool ShallMoveToEngage(Enemy enemy, out string reason)
    {
        if (enemy.IsVisible)
        {
            reason = "enemyVisible";
            return false;
        }
        if (Bot.Memory.Health.HealthStatus == ETagStatus.Dying)
        {
            reason = "imDying";
            return false;
        }
        if (enemy.KnownPlaces.TimeSinceLastKnownUpdated > MOVE_TO_ENGAGE_MAX_TIME_SINCE_KNOWN)
        {
            reason = "knownTooOld";
            return false;
        }

        bool unreachable = enemy.Path.PathToEnemyStatus != NavMeshPathStatus.PathComplete;
        if (!unreachable && !enemy.IsSniper)
        {
            reason = "canWalkToEnemy";
            return false;
        }

        if (!_firingPositionFinder.Find(enemy))
        {
            reason = "noFiringPosition";
            return false;
        }

        reason = unreachable ? "cantReachEnemy" : "sniperOutOfReach";
        return true;
    }

    private bool shallShootDistantEnemy(Enemy enemy, out string reason)
    {
        if (
            _endShootDistTargetTime > Time.time
            && Bot.Decision.CurrentCombatDecision == ECombatDecision.ShootDistantEnemy
            && Bot.Memory.Health.HealthStatus != ETagStatus.Dying
        )
        {
            reason = "shootingDistantEnemy";
            return true;
        }
        if (
            _nextShootDistTargetTime < Time.time
            && enemy.RealDistance > Bot.Info.FileSettings.Shoot.MaxPointFireDistance
            && enemy.IsVisible
            && enemy.CanShoot
            && (Bot.Memory.Health.HealthStatus == ETagStatus.Healthy || Bot.Memory.Health.HealthStatus == ETagStatus.Injured)
        )
        {
            float timeAdd = 6f * UnityEngine.Random.Range(0.75f, 1.25f);
            _nextShootDistTargetTime = Time.time + timeAdd;
            _endShootDistTargetTime = Time.time + timeAdd / 3f;
            reason = "shootingDistantEnemy";
            return true;
        }
        reason = string.Empty;
        return false;
    }

    private bool shallSearch(Enemy enemy, out string reason)
    {
        if (Bot.Decision.CurrentCombatDecision != ECombatDecision.Search && Bot.Decision.SquadDecisions.SquadPushIsFull(enemy))
        {
            reason = "squadOverwatch";
            DebugShallSearch = false;
            return false;
        }

        bool shallSearch = Bot.Search.Decider.ShallStartSearch(enemy, out SearchReasonsStruct reasons);
        DebugSearchReasons = reasons;
        DebugShallSearch = shallSearch;
        if (shallSearch)
        {
            reason = "wantToSearch";
        }
        else
        {
            reason = "cantSearch";
        }
        return shallSearch;
    }

    private bool shallStandAndShoot(Enemy enemy, out string reason, EnemyList KnownEnemies)
    {
        if (!enemy.IsVisible)
        {
            reason = "cantSeeEnemy";
            return false;
        }
        if (!enemy.CanShoot)
        {
            reason = "cantShootEnemy";
            return false;
        }
        if (BotOwner.WeaponManager?.HaveBullets == false)
        {
            reason = "noBullets";
            return false;
        }
        if (enemy.RealDistance > Bot.Info.WeaponInfo.EffectiveWeaponDistance * 1.25f)
        {
            reason = "outOfRange";
            return false;
        }
        if (enemy.IsZombie)
        {
            bool hasShooterContact = false;
            foreach (var knownEnemy in KnownEnemies)
            {
                if (knownEnemy?.IsZombie != true)
                {
                    hasShooterContact = true;
                }
            }
            if (!hasShooterContact)
            {
                reason = "shootZombie";
                return true;
            }
        }
        bool searchingForEnemy = enemy.Events.OnSearch.Value;
        float holdGroundInterval = Bot.Info.HoldGroundDelay;
        if (searchingForEnemy)
        {
            holdGroundInterval = Mathf.Max(holdGroundInterval, 0.5f) * UnityEngine.Random.Range(0.66f, 1.33f);
        }
        if (holdGroundInterval <= 0.0f)
        {
            reason = "wontHoldGround";
            return false;
        }

        if (!enemy.EnemyLookingAtMe)
        {
            reason = "enemyNotLooking";
            return true;
        }

        float visibleFor = Time.time - enemy.Vision.VisibleStartTime;
        if (visibleFor > holdGroundInterval)
        {
            reason = "visibleTooLong";
            return false;
        }

        if (visibleFor < holdGroundInterval / 1.5f)
        {
            reason = "holdingFromTime";
            return true;
        }
        else if (Bot.Cover.CheckLimbsForCover(enemy))
        {
            reason = "holdingHaveSomeCover";
            return true;
        }
        reason = "outOfTime";
        return false;
    }

    private CoverSettings CoverSettings
    {
        get { return SAINPlugin.LoadedPreset.GlobalSettings.General.Cover; }
    }

    private float ShiftCoverChangeDecisionTime
    {
        get { return CoverSettings.ShiftCoverChangeDecisionTime; }
    }

    // Personality multiplier was defined in presets but never applied upstream.
    private float ShiftCoverTimeSinceSeen
    {
        get { return CoverSettings.ShiftCoverTimeSinceSeen * Bot.Info.PersonalitySettings.Cover.ShiftCoverTimeMultiplier; }
    }

    private float ShiftCoverTimeSinceEnemyCreated
    {
        get { return CoverSettings.ShiftCoverTimeSinceEnemyCreated * Bot.Info.PersonalitySettings.Cover.ShiftCoverTimeMultiplier; }
    }

    private float ShiftCoverNoEnemyResetTime
    {
        get { return CoverSettings.ShiftCoverNoEnemyResetTime; }
    }

    private float ShiftCoverNewCoverTime
    {
        get { return CoverSettings.ShiftCoverNewCoverTime; }
    }

    private float ShiftCoverResetTime
    {
        get { return CoverSettings.ShiftCoverResetTime; }
    }

    private float _nextShootDistTargetTime;
    private float _endShootDistTargetTime;
    private float TimeForNewShift;
    private float ShiftResetTimer;
}
