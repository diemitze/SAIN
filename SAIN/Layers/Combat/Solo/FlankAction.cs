using System.Text;
using DrakiaXYZ.BigBrain.Brains;
using EFT;
using SAIN.Models.Enums;
using SAIN.SAINComponent.Classes.Decision;
using SAIN.SAINComponent.Classes.EnemyClasses;
using UnityEngine;

namespace SAIN.Layers.Combat.Solo;

internal class FlankAction(BotOwner bot) : BotAction(bot, nameof(FlankAction)), IBotAction
{
    private const float RECALC_PATH_INTERVAL = 2f;
    private const float SPRINT_MIN_DISTANCE = 20f;
    // Final approach is slow and low so the flanker isn't heard sprinting into position.
    private const float SNEAK_DISTANCE = 15f;
    private const float SNEAK_POSE = 0.6f;
    private const float SNEAK_SPEED = 0.5f;

    private float _recalcPathTime;

    private FlankController Flank
    {
        get { return Bot.Decision.SquadDecisions.Flank; }
    }

    public override void Start()
    {
        base.Start();
        _recalcPathTime = 0f;
        if (Bot.Squad.BotInGroup && Bot.Talk.GroupTalk.FriendIsClose)
        {
            Bot.Talk.Say(EPhraseTrigger.CoverMe, null, true);
        }
    }

    public override void Update(CustomLayer.ActionData data)
    {
        Vector3? point = Flank.Position;
        if (point == null)
        {
            return;
        }

        if (Flank.Arrived)
        {
            if (Bot.Mover.Moving)
            {
                Bot.Mover.Stop();
            }
            Bot.Mover.SetTargetPose(SNEAK_POSE);
            return;
        }

        float distance = (point.Value - Bot.Position).magnitude;
        bool sneak = distance < SNEAK_DISTANCE;
        Bot.Mover.SetTargetPose(sneak ? SNEAK_POSE : 1f);
        Bot.Mover.SetTargetMoveSpeed(sneak ? SNEAK_SPEED : 1f);

        if (_recalcPathTime > Time.time)
        {
            return;
        }
        _recalcPathTime = Time.time + RECALC_PATH_INTERVAL;

        bool sprint = !BotOwner.Memory.IsUnderFire && distance > SPRINT_MIN_DISTANCE;
        if (sprint && Bot.Mover.RunToPoint(point.Value, true, -1f, ESprintUrgency.Middle))
        {
            return;
        }
        Bot.Mover.WalkToPoint(point.Value, true);
    }

    public override void OnSteeringTicked()
    {
        Enemy enemy = Bot.GoalEnemy;
        if (TryShootAnyTarget(enemy))
        {
            Bot.Steering.SteerByPriority(enemy, false);
            return;
        }
        // Watch the route while travelling, then come round the corner already aimed at the target.
        Vector3? point = Flank.Position;
        bool closeToPoint = point != null && (point.Value - Bot.Position).sqrMagnitude < SNEAK_DISTANCE * SNEAK_DISTANCE;
        if (!closeToPoint && Bot.Mover.Moving && Bot.Steering.LookToMovingDirection())
        {
            return;
        }
        Bot.Steering.LookToLastKnownEnemyPosition(enemy);
    }

    public override void Stop()
    {
        base.Stop();
        Bot.Mover.SetTargetMoveSpeed(1f);
    }

    public override void BuildDebugText(StringBuilder stringBuilder)
    {
        stringBuilder.AppendLine("Flank");
        Vector3? point = Flank.Position;
        if (point != null)
        {
            stringBuilder.AppendLine($"Distance to flank point: {(point.Value - Bot.Position).magnitude:0.0}");
            stringBuilder.AppendLine($"Arrived: {Flank.Arrived}");
        }
    }
}
