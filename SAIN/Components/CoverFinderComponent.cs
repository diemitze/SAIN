using System.Collections;
using System.Collections.Generic;
using EFT;
using SAIN.Helpers;
using SAIN.Models.Enums;
using SAIN.Plugin;
using SAIN.Preset;
using SAIN.Preset.Shared.Enums;
using SAIN.Preset.Shared.GlobalSettings;
using SAIN.SAINComponent.Classes.EnemyClasses;
using SAIN.SAINComponent.SubComponents.CoverFinder;
using UnityEngine;

namespace SAIN.Components.CoverFinder;

public class CoverFinderComponent : BotComponentBase
{
    private const float FIND_COVER_INTERVAL = 1f / 10f;

    public ECoverFinderStatus CurrentStatus { get; private set; }

    public BotComponent Bot { get; private set; }
    public List<CoverPoint> CoverPoints { get; } = [];
    private CoverAnalyzer CoverAnalyzer { get; set; }

    public void Init(BotComponent bot)
    {
        base.Init(bot.PlayerComponent, bot.BotOwner);
        Bot = bot;

        CoverAnalyzer = new CoverAnalyzer(bot, this);

        bot.BotActivation.BotActiveToggle.OnToggle += botEnabled;
        bot.BotActivation.BotStandByToggle.OnToggle += botInStandBy;
        bot.OnDispose += botDisposed;
    }

#if DEBUG
    public void Update()
    {
        if (SAINPlugin.LoadedPreset.GlobalSettings.General.Cover.DebugCoverFinder && CoverPoints.Count > 0)
        {
            DebugGizmos.DrawLine(CoverPoints.PickRandom().Position, Bot.Transform.EyePosition, Color.yellow, 0.05f, 0.1f);
        }
    }
#endif

    public override void Dispose()
    {
        base.Dispose();
        StopLooking();
        StopAllCoroutines();
        if (Bot != null)
        {
            Bot.OnDispose -= botDisposed;
            Bot.BotActivation.BotActiveToggle.OnToggle -= botEnabled;
            Bot.BotActivation.BotStandByToggle.OnToggle -= botInStandBy;
        }
        Destroy(this);
    }

    private void botInStandBy(bool value)
    {
        if (value)
        {
            ToggleCoverFinder(false);
        }
    }

    private void botEnabled(bool value)
    {
        if (!value)
        {
            ToggleCoverFinder(false);
        }
    }

    public void ToggleCoverFinder(bool value)
    {
        switch (value)
        {
            case true:
                LookForCover();
                break;

            case false:
                StopLooking();
                break;
        }
    }

    public void LookForCover()
    {
        _findCoverPointsCoroutine ??= StartCoroutine(FindCoverLoop());
    }

    public void StopLooking()
    {
        if (_findCoverPointsCoroutine != null)
        {
            CurrentStatus = ECoverFinderStatus.None;
            StopCoroutine(_findCoverPointsCoroutine);
            _findCoverPointsCoroutine = null;
            CoverPoints.Clear();
        }
    }

    private float _nextGetCollidersTime;
    private float _nextHandleListsTime;
    private Vector3 _lastHandleListsPosition;
    private readonly SainBotCoverData CoverData = new();

    // Filled over many frames, then swapped in so readers never see a half-built list.
    private readonly List<CoverPoint> _scanPoints = [];

    private const float FAILED_COLLIDER_RETRY_TIME = 2f;
    private const float FAILED_COLLIDER_TARGET_MOVE_SQR = 3f * 3f;

    private IEnumerator FindCoverLoop()
    {
        WaitForSeconds wait = new(FIND_COVER_INTERVAL);
        WaitForSeconds liteWait = new(LiteScavs.COVER_SCAN_INTERVAL);
        while (Bot != null)
        {
            long profilerStart = SainProfiler.Start();
            bool liteScav = Bot.IsLiteScav;
            bool lite = liteScav || PerformanceMode;
            Enemy enemy = Bot.EnemyController.GoalEnemy;
            if (enemy != null && !(liteScav && SkipForBackgroundFight(enemy)))
            {
                int max = 5;
                CurrentStatus = ECoverFinderStatus.SearchingColliders;

                float time = Time.time;
                if (_nextGetCollidersTime < time)
                {
                    _nextGetCollidersTime = time + (lite ? LiteScavs.COVER_QUERY_INTERVAL : 4f);
                    SainBotCoverData.BotColliderQueryParams queryParams = new()
                    {
                        origin = Bot.NavMeshPosition + Vector3.up * 0.25f,
                        halfExtents = new Vector3(35, 5, 35),
                        // No Foliage layer, bushes stop no bullets
                        mask = LayersMaskController.HighPolyWithTerrainMask,
                        minColliderSize = new(0.25f, CoverMinHeight, 0.25f),
                        maxColliderSize = new(30f, 30f, 30f),
                    };
                    CoverData.OverlapBoxAndFilter(queryParams);
                    _nextHandleListsTime = 0f;
                }

                Vector3 navPosition = Bot.NavMeshPosition;
                if (_nextHandleListsTime < time || (navPosition - _lastHandleListsPosition).sqrMagnitude > 1f)
                {
                    _nextHandleListsTime = time + 1f;
                    _lastHandleListsPosition = navPosition;
                    CoverData.HandleLists(navPosition);
                }

                _totalChecked = 0;

                _scanPoints.Clear();
                List<SainBotColliderData> validCollders = CoverData.ValidCollidersList;
                int validCount = validCollders.Count;
                for (int i = 0; i < validCount && i < validCollders.Count; i++)
                {
                    SainBotColliderData colliderData = validCollders[i];
                    Collider collider = colliderData.Collider;
                    if (collider == null)
                    {
                        continue;
                    }
                    _totalChecked++;
                    enemy = Bot.EnemyController.GoalEnemy;
                    if (enemy == null || enemy.LastKnownPosition == null)
                    {
                        break;
                    }
                    time = Time.time;
                    Vector3 targetPosition = enemy.LastKnownPosition.Value;
                    Vector3 botPosition = Bot.NavMeshPosition;
                    Vector3 targetDirNormal = (targetPosition - botPosition).normalized;
                    bool didWork = true;
                    CoverPoint existing = colliderData.CoverPoint;
                    if (existing != null)
                    {
                        // Only change IsBad when a recheck actually ran, or failed points flip back to good.
                        if (existing.ShallUpdate(enemy.EnemyProfileId))
                        {
                            existing.CoverData.IsBad = !CoverAnalyzer.RecheckCoverPoint(
                                existing,
                                targetPosition,
                                targetDirNormal,
                                botPosition,
                                out _
                            );
                            // The position setter ignores an unchanged position, so without this the ShallUpdate throttle never engaged.
                            existing.CoverData.TimeLastUpdated = time;
                        }
                        else
                        {
                            didWork = false;
                        }
                        if (!existing.CoverData.IsBad)
                        {
                            _scanPoints.Add(existing);
                        }
                    }
                    else if (
                        time < colliderData.RetryTime
                        && (targetPosition - colliderData.FailedTargetPosition).sqrMagnitude < FAILED_COLLIDER_TARGET_MOVE_SQR
                    )
                    {
                        didWork = false;
                    }
                    else if (
                        CoverAnalyzer.CheckCreateNewCoverPoint(
                            collider,
                            targetPosition,
                            botPosition,
                            targetDirNormal,
                            out CoverPoint newPoint,
                            out _
                        )
                    )
                    {
                        _scanPoints.Add(newPoint);
                        colliderData.CoverPoint = newPoint;
                        validCollders[i] = colliderData;
                    }
                    else
                    {
                        colliderData.RetryTime = time + (lite ? FAILED_COLLIDER_RETRY_TIME * 2f : FAILED_COLLIDER_RETRY_TIME);
                        colliderData.FailedTargetPosition = targetPosition;
                        validCollders[i] = colliderData;
                    }
                    if (_scanPoints.Count >= max)
                    {
                        break;
                    }

                    if (didWork)
                    {
                        SainProfiler.Stop(SainProfiler.Section.CoverFinder, profilerStart);
                        yield return null;
                        profilerStart = SainProfiler.Start();
                    }
                }
                sort(_scanPoints.Count, _scanPoints);
                CoverPoints.Clear();
                CoverPoints.AddRange(_scanPoints);
#if DEBUG
                log(CoverPoints.Count);
#endif
            }
            CurrentStatus = ECoverFinderStatus.None;
            SainProfiler.Stop(SainProfiler.Section.CoverFinder, profilerStart);
            yield return lite ? liteWait : wait;
        }
    }

    /// <summary>
    /// Scav fighting another bot far from any human: nobody will see it, skip the cover search.
    /// </summary>
    private bool SkipForBackgroundFight(Enemy enemy)
    {
        return enemy.IsAI
            && GlobalSettingsClass.Instance.General.AILimit.LimitAIvsAIGlobal
            && !Bot.EnemyController.ActiveHumanEnemy
            && Bot.CurrentAILimit >= AILimitSetting.Far;
    }

    private void sort(int coverCount, List<CoverPoint> points)
    {
        if (coverCount < 2)
        {
            return;
        }

        OrderPointsByPathDist(points);
    }

    private void log(int coverCount)
    {
        if (!DebugCoverFinder)
        {
            return;
        }

        if (_debugLogTimer < Time.time)
        {
            _debugLogTimer = Time.time + 1f;
            if (coverCount > 0)
            {
                Logger.LogInfo(
                    $"[{BotOwner.name}] - Found [{coverCount}] CoverPoints. Colliders checked: [{_totalChecked}] Collider Array Size = [{CoverData.ValidCollidersList.Count}]"
                );
            }
            else
            {
                Logger.LogWarning(
                    $"[{BotOwner.name}] - No Cover Found! Valid Colliders checked: [{_totalChecked}] Collider Array Size = [{CoverData.ValidCollidersList.Count}]"
                );
            }
        }
    }

    public static void OrderPointsByPathDist(List<CoverPoint> points)
    {
        points.Sort((x, y) => x.PathData.PathLength.CompareTo(y.PathData.PathLength));
    }

    public void OnDestroy()
    {
        StopLooking();
        StopAllCoroutines();
    }

    private void botDisposed()
    {
        Dispose();
    }

    private int _totalChecked;
    private float _debugLogTimer = 0f;
    private Coroutine _findCoverPointsCoroutine;

    public static bool PerformanceMode { get; private set; } = false;
    public static float CoverMinHeight { get; private set; } = 0.5f;
    public static float CoverMinEnemyDist { get; private set; } = 5f;
    public static float CoverMinEnemyDistSqr { get; private set; } = 25f;
    public static bool DebugCoverFinder { get; private set; } = false;

    static CoverFinderComponent()
    {
        PresetHandler.OnPresetUpdated += updateSettings;
        updateSettings(SAINPresetClass.Instance);
    }

    private static void updateSettings(SAINPresetClass preset)
    {
        PerformanceMode = SAINPlugin.LoadedPreset.GlobalSettings.General.Performance.PerformanceMode;
        CoverMinHeight = SAINPlugin.LoadedPreset.GlobalSettings.General.Cover.CoverMinHeight;
        CoverMinEnemyDist = SAINPlugin.LoadedPreset.GlobalSettings.General.Cover.CoverMinEnemyDistance;
        CoverMinEnemyDistSqr = CoverMinEnemyDist * CoverMinEnemyDist;
        DebugCoverFinder = SAINPlugin.LoadedPreset.GlobalSettings.General.Cover.DebugCoverFinder;
    }
}
