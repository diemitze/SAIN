using UnityEngine;

namespace SAIN.SAINComponent.Classes.WeaponFunction;

/// <summary>
/// EFT validates the arc with an ideal parabola, but the real throw is a Rigidbody impulse: speed is
/// Force * 0.5 / 0.5 (bot throw mass over rigidbody mass) = 1.3x the solved speed, with 0.1 linear drag,
/// and the grenade then bounces off surfaces with about 0.1 bounciness and high friction. This re-solves
/// the launch speed for the real physics and simulates the landing before a throw is allowed.
/// </summary>
public static class GrenadeSafety
{
    // Release point drops about this much when the bot crouches for the throw.
    private const float CROUCH_DROP = 0.45f;
    private const float NEAR_OBSTRUCTION_DIST = 2.2f;
    private const float MIN_FIRST_IMPACT_DIST = 3.5f;
    private const float SELF_SAFE_DIST = 7f;
    private const float MAX_REST_FROM_TARGET = 8f;

    // Rigidbody drag from the grenade prefabs, physics materials (metal grenade on concrete/soil) from physicsmaterials.bundle.
    private const float DRAG = 0.1f;
    private const float RESTITUTION = 0.08f;
    private const float FRICTION = 0.9f;

    // Doors and trees stop a real grenade but are not in the plain high poly mask.
    private static readonly int ObstacleMask = LayersMaskController.GrenadeObstaclesColliderMask | LayerMask.GetMask("Foliage");

    private const float STEP = 0.05f;
    private const float MAX_SIM_TIME = 3.5f;
    private const float REST_SPEED = 0.4f;

    public static Vector3 CrouchedOrigin(Vector3 weaponRoot, float poseLevel)
    {
        return weaponRoot - Vector3.up * (CROUCH_DROP * Mathf.Clamp01(poseLevel));
    }

    /// <summary> The first stretch of the throw, with the random offset applied, must not run into geometry. </summary>
    public static bool ClearInFront(Vector3 origin, Vector3 direction, Vector3 offset)
    {
        Vector3 dir = direction + offset;
        if (dir.sqrMagnitude < 0.0001f)
        {
            return false;
        }
        return !Physics.Raycast(origin, dir.normalized, NEAR_OBSTRUCTION_DIST, ObstacleMask);
    }

    /// <summary>
    /// Sets the launch speed so the real flight reaches the target, then checks where the grenade first hits
    /// and where it ends up. False if it would hit something close or end near the thrower.
    /// </summary>
    public static bool CalibrateAndCheck(AIGreanageThrowData data, Vector3 origin, Vector3 offset, Vector3 thrower)
    {
        Vector3 dir = (data.Direction + offset).normalized;
        Vector3 flat = data.Target - origin;
        float height = data.Target.y - origin.y;
        flat.y = 0f;
        float range = flat.magnitude;
        if (range < 1f || dir.y <= 0.01f)
        {
            return false;
        }

        float speed = SolveSpeed(dir, range, height);
        if (speed <= 0f)
        {
            return false;
        }
        // Real launch speed equals Force for the bot mass and rigidbody mass.
        data.Force = speed;

        Simulate(origin, dir * speed, out Vector3 firstImpact, out Vector3 rest);

        if ((firstImpact - origin).magnitude < MIN_FIRST_IMPACT_DIST)
        {
            return false;
        }
        Vector3 fromThrower = rest - thrower;
        fromThrower.y *= 0.5f;
        if (fromThrower.sqrMagnitude < SELF_SAFE_DIST * SELF_SAFE_DIST)
        {
            return false;
        }
        Vector3 fromTarget = rest - data.Target;
        return fromTarget.sqrMagnitude < MAX_REST_FROM_TARGET * MAX_REST_FROM_TARGET;
    }

    // Horizontal distance flown when the arc comes back down to the target height, without collisions.
    private static float FlightRange(Vector3 dir, float speed, float height)
    {
        float gravity = Mathf.Abs(Physics.gravity.y);
        Vector3 velocity = dir * speed;
        float x = 0f;
        float y = 0f;
        float decay = Mathf.Exp(-DRAG * STEP);
        for (float t = 0f; t < MAX_SIM_TIME * 2f; t += STEP)
        {
            velocity.y -= gravity * STEP;
            velocity *= decay;
            float flatSpeed = new Vector2(velocity.x, velocity.z).magnitude;
            float nextY = y + velocity.y * STEP;
            if (velocity.y < 0f && nextY <= height)
            {
                float frac = (y - height) / Mathf.Max(0.0001f, y - nextY);
                return x + flatSpeed * STEP * frac;
            }
            x += flatSpeed * STEP;
            y = nextY;
        }
        return x;
    }

    private static float SolveSpeed(Vector3 dir, float range, float height)
    {
        float lo = 2f;
        float hi = 45f;
        if (FlightRange(dir, hi, height) < range)
        {
            return -1f;
        }
        for (int i = 0; i < 14; i++)
        {
            float mid = (lo + hi) * 0.5f;
            if (FlightRange(dir, mid, height) < range)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }
        return hi;
    }

    private static void Simulate(Vector3 origin, Vector3 velocity, out Vector3 firstImpact, out Vector3 rest)
    {
        float gravity = Mathf.Abs(Physics.gravity.y);
        float decay = Mathf.Exp(-DRAG * STEP);
        Vector3 position = origin;
        firstImpact = Vector3.zero;
        bool hitYet = false;

        for (float t = 0f; t < MAX_SIM_TIME; t += STEP)
        {
            velocity.y -= gravity * STEP;
            velocity *= decay;
            Vector3 move = velocity * STEP;
            float length = move.magnitude;
            if (length < 0.0001f)
            {
                break;
            }
            if (Physics.Raycast(position, move / length, out RaycastHit hit, length + 0.04f, ObstacleMask))
            {
                position = hit.point + hit.normal * 0.04f;
                if (!hitYet)
                {
                    hitYet = true;
                    firstImpact = hit.point;
                }
                Vector3 normal = hit.normal;
                float into = Vector3.Dot(velocity, normal);
                if (into < 0f)
                {
                    Vector3 normalPart = normal * into;
                    Vector3 tangent = velocity - normalPart;
                    float tangentSpeed = tangent.magnitude;
                    float cut = FRICTION * (1f + RESTITUTION) * -into;
                    tangent = tangentSpeed > cut ? tangent * ((tangentSpeed - cut) / tangentSpeed) : Vector3.zero;
                    velocity = tangent - normalPart * RESTITUTION;
                }
                if (velocity.magnitude < REST_SPEED)
                {
                    break;
                }
                continue;
            }
            position += move;
        }
        rest = position;
        if (!hitYet)
        {
            firstImpact = position;
        }
    }
}
