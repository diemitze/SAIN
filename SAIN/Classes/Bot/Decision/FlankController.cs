using SAIN.Components;
using SAIN.SAINComponent.Classes.EnemyClasses;
using SAIN.SAINComponent.SubComponents.CoverFinder;
using UnityEngine;
using UnityEngine.AI;

namespace SAIN.SAINComponent.Classes.Decision;

/// <summary>
/// One squad member peels off to a side angle while a squadmate keeps the enemy pinned.
/// </summary>
public class FlankController(BotComponent bot) : BotBase(bot)
{
    private const float SEARCH_INTERVAL = 3f;
    private const float MAX_FLANK_TIME = 45f;
    private const float HOLD_AT_POINT_TIME = 6f;
    private const float ARRIVE_DISTANCE = 2f;
    private const float COOLDOWN_MIN = 40f;
    private const float COOLDOWN_MAX = 80f;
    private const float MIN_PATH_DIST_TO_ENEMY = 10f;
    private const float MAX_PATH_LENGTH = 120f;
    private const float NAV_SAMPLE_RANGE = 3f;
    private const float EYE_HEIGHT = 1.5f;

    private static readonly float[] _angles = [90f, 70f, 115f];
    private static readonly float[] _radii = [18f, 28f, 40f];

    public Vector3? Position { get; private set; }
    public bool Active { get; private set; }

    private Enemy _enemy;
    private float _startTime;
    private float _arrivedTime = -1f;
    private float _nextSearchTime;
    private float _cooldownUntil;

    public bool OnCooldown
    {
        get { return _cooldownUntil > Time.time; }
    }

    public bool IsFlanking(Enemy enemy)
    {
        return Active && enemy != null && _enemy == enemy;
    }

    public bool TryStart(Enemy enemy, Vector3 pinnerPosition)
    {
        if (_nextSearchTime > Time.time)
        {
            return false;
        }
        _nextSearchTime = Time.time + SEARCH_INTERVAL;

        Vector3? point = Search(enemy, pinnerPosition);
        if (point == null)
        {
            return false;
        }
        Position = point;
        _enemy = enemy;
        _startTime = Time.time;
        _arrivedTime = -1f;
        Active = true;
        return true;
    }

    /// <summary> False once the flank is done, timed out or the bot got eyes on the target. </summary>
    public bool Continue(Enemy enemy)
    {
        if (!Active || enemy != _enemy || Position == null)
        {
            End();
            return false;
        }
        if (enemy.IsVisible || Time.time - _startTime > MAX_FLANK_TIME)
        {
            End();
            return false;
        }
        if (_arrivedTime < 0f && (Position.Value - Bot.Position).sqrMagnitude < ARRIVE_DISTANCE * ARRIVE_DISTANCE)
        {
            _arrivedTime = Time.time;
        }
        if (_arrivedTime > 0f && Time.time - _arrivedTime > HOLD_AT_POINT_TIME)
        {
            End();
            return false;
        }
        return true;
    }

    public bool Arrived
    {
        get { return _arrivedTime > 0f; }
    }

    public void End()
    {
        if (Active)
        {
            _cooldownUntil = Time.time + Random.Range(COOLDOWN_MIN, COOLDOWN_MAX);
        }
        Active = false;
        Position = null;
        _enemy = null;
        _arrivedTime = -1f;
    }

    private Vector3? Search(Enemy enemy, Vector3 pinnerPosition)
    {
        Vector3? lastKnown = enemy.KnownPlaces.LastKnownPosition;
        if (lastKnown == null)
        {
            return null;
        }
        Vector3 enemyPos = lastKnown.Value;
        Vector3 enemyHead = enemyPos + Vector3.up * EYE_HEIGHT;
        Vector3 botPos = Bot.Position;
        float maxShootDist = Bot.Info.WeaponInfo.EffectiveWeaponDistance;

        Vector3 pinnerDir = pinnerPosition - enemyPos;
        pinnerDir.y = 0f;
        if (pinnerDir.sqrMagnitude < 0.01f)
        {
            return null;
        }
        pinnerDir.Normalize();

        // Start on the side the bot is already on so it doesn't cross the pinner's line of fire.
        Vector3 botDir = botPos - enemyPos;
        float preferredSide = Vector3.Cross(pinnerDir, botDir).y >= 0f ? 1f : -1f;

        for (int s = 0; s < 2; s++)
        {
            float side = s == 0 ? preferredSide : -preferredSide;
            for (int a = 0; a < _angles.Length; a++)
            {
                Vector3 dir = Quaternion.Euler(0f, _angles[a] * side, 0f) * pinnerDir;
                for (int r = 0; r < _radii.Length; r++)
                {
                    float radius = _radii[r];
                    if (radius > maxShootDist)
                    {
                        break;
                    }
                    if (CheckCandidate(enemyPos + dir * radius, enemyPos, enemyHead, pinnerPosition, botPos, out Vector3 result))
                    {
                        return result;
                    }
                }
            }
        }
        return null;
    }

    private bool CheckCandidate(Vector3 candidate, Vector3 enemyPos, Vector3 enemyHead, Vector3 pinnerPos, Vector3 botPos, out Vector3 result)
    {
        result = default;
        if (!NavMesh.SamplePosition(candidate, out NavMeshHit navHit, NAV_SAMPLE_RANGE, NavMesh.AllAreas))
        {
            return false;
        }
        Vector3 point = navHit.position;

        // A flank point is useless without a shot from it.
        Vector3 eye = point + Vector3.up * EYE_HEIGHT;
        Vector3 toEnemy = enemyHead - eye;
        if (Physics.Raycast(eye, toEnemy, toEnemy.magnitude, LayersMaskController.HighPolyWithTerrainMaskAI))
        {
            return false;
        }

        if (!Bot.Mover.CanGoToPoint(point, out NavMeshPath path, true))
        {
            return false;
        }

        Vector3[] corners = path.corners;
        float length = 0f;
        float minDistSqr = MIN_PATH_DIST_TO_ENEMY * MIN_PATH_DIST_TO_ENEMY;
        for (int i = 0; i < corners.Length - 1; i++)
        {
            length += (corners[i + 1] - corners[i]).magnitude;
            if (CoverAnalyzer.IsPositionNearLineSegment(enemyPos, corners[i], corners[i + 1], minDistSqr))
            {
                return false;
            }
            if (SegmentsCross2D(corners[i], corners[i + 1], pinnerPos, enemyPos))
            {
                return false;
            }
        }

        float straight = (point - botPos).magnitude;
        if (length > MAX_PATH_LENGTH || length > straight * 2.5f + 10f)
        {
            return false;
        }

        result = point;
        return true;
    }

    private static bool SegmentsCross2D(Vector3 a1, Vector3 a2, Vector3 b1, Vector3 b2)
    {
        float d1 = Cross2D(b2 - b1, a1 - b1);
        float d2 = Cross2D(b2 - b1, a2 - b1);
        float d3 = Cross2D(a2 - a1, b1 - a1);
        float d4 = Cross2D(a2 - a1, b2 - a1);
        return d1 * d2 < 0f && d3 * d4 < 0f;
    }

    private static float Cross2D(Vector3 a, Vector3 b)
    {
        return a.x * b.z - a.z * b.x;
    }
}
