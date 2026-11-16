using DrakiaXYZ.BigBrain.Brains;
using EFT;
using SAIN.SAINComponent.Classes.EnemyClasses;
using UnityEngine;

namespace SAIN.Layers.Combat.Solo;

/// <summary>
/// Walks the bot to a mounted gun and fires from it. Target choice, the mount animation and the gun's arc are left
/// to vanilla BotStationaryWeaponData; EnemyDecisionClass picks the gun and decides how long to stay.
/// </summary>
internal class UseStationaryAction(BotOwner bot) : BotAction(bot, nameof(UseStationaryAction)), IBotAction
{
    private const float MOVE_UPDATE_INTERVAL = 0.5f;
    private const float SPRINT_DISTANCE = 12f;

    private float _nextMoveUpdateTime;

    public override void Update(CustomLayer.ActionData data)
    {
        var stationary = BotOwner.WeaponManager?.Stationary;
        if (stationary == null)
        {
            return;
        }

        // Any movement order while mounted pulls the bot off the gun.
        if (stationary.Taken)
        {
            return;
        }

        var link = stationary.CurLink;
        if (link?.Weapon == null)
        {
            return;
        }

        if (stationary.IsClose())
        {
            stationary.Take();
            return;
        }

        if (_nextMoveUpdateTime < Time.time)
        {
            _nextMoveUpdateTime = Time.time + MOVE_UPDATE_INTERVAL;
            Vector3 operatorPos = link.Weapon.OperatorPosition;
            float distance = (operatorPos - Bot.Position).magnitude;
            if (distance > SPRINT_DISTANCE && BotOwner.CanSprintPlayer)
            {
                Bot.Mover.RunToPoint(operatorPos, false);
            }
            else
            {
                Bot.Mover.WalkToPoint(operatorPos, false);
            }
        }
    }

    public override void OnSteeringTicked()
    {
        Enemy enemy = Bot.GoalEnemy;
        var stationary = BotOwner.WeaponManager?.Stationary;

        if (stationary?.Taken == true)
        {
            // No behaviour checks so the gun keeps hammering your cover through the whole linger window.
            if (!Shoot.ShootAnyVisibleEnemies(enemy))
            {
                Bot.Suppression.TrySuppressAnyEnemy(enemy, Bot.EnemyController.KnownEnemies, withBehaviorChecks: false);
            }
            if (!Bot.Steering.SteerByPriority(enemy, false))
            {
                Bot.Steering.LookToLastKnownEnemyPosition(enemy);
            }
            return;
        }

        if (!TryShootAnyTarget(enemy))
        {
            Bot.Aim.LoseAimTarget();
        }
        if (!Bot.Steering.SteerByPriority(enemy, false))
        {
            Bot.Steering.LookToMovingDirection();
        }
    }

    public override void Stop()
    {
        var stationary = BotOwner.WeaponManager?.Stationary;
        if (stationary?.Taken == true)
        {
            stationary.DropCurWeapon(false, true);
        }
        else
        {
            ReleaseUntakenGun(stationary);
        }
        base.Stop();
    }

    /// <summary>
    /// Vanilla DropCurWeapon does nothing until the gun is Taken, so a bot that stops on the way kept the gun
    /// reserved (link owner set) and no other bot could use it.
    /// </summary>
    public static void ReleaseUntakenGun(BotStationaryWeaponData stationary)
    {
        if (stationary != null && !stationary.Taken && stationary.CurLink != null)
        {
            stationary.SetCurLink(null);
            stationary.WantToTake = false;
        }
    }
}
