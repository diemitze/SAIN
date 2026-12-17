using EFT;
using SAIN.Components;
using SAIN.SAINComponent.Classes.EnemyClasses;
using SAIN.Preset.Shared.Enums;
using SAIN.Preset.Shared.Models.Preset.Personalities;
using UnityEngine;

namespace SAIN.SAINComponent.Classes.Talk;

/// <summary>
/// Flavour lines picked by personality and situation. Everything goes through SAINBotTalkClass.Say,
/// so the normal talk gates, phrase delays and the PMC voice option still apply.
/// </summary>
public class PersonalityVoice(BotComponent bot) : BotBase(bot)
{
    private const float CHECK_INTERVAL = 1.5f;
    private const float MIN_GAP_BETWEEN_LINES = 12f;
    private const float KILL_WINDOW = 4f;
    private const float HOLD_MIN_SINCE_SEEN = 2f;
    private const float HOLD_MAX_SINCE_SEEN = 25f;
    private const float STILL_SPEED_SQR = 0.25f;

    private float _nextCheck;
    private float _nextLine;
    private float _nextHoldLine;
    private float _nextBanter;
    private float _lastKillTime = -100f;
    private bool _killHandled = true;
    private bool _subscribed;

    public void Init()
    {
        if (Bot.EnemyController?.Events != null && !_subscribed)
        {
            Bot.EnemyController.Events.OnEnemyKilled += onEnemyKilled;
            _subscribed = true;
        }
    }

    public void Dispose()
    {
        if (_subscribed && Bot?.EnemyController?.Events != null)
        {
            Bot.EnemyController.Events.OnEnemyKilled -= onEnemyKilled;
        }
        _subscribed = false;
    }

    private void onEnemyKilled(Player player)
    {
        _lastKillTime = Time.time;
        _killHandled = false;
    }

    public void ManualUpdate()
    {
        if (!SAINPlugin.PersonalityVoiceEnabled.Value)
        {
            return;
        }
        float time = Time.time;
        if (time < _nextCheck)
        {
            return;
        }
        _nextCheck = time + CHECK_INTERVAL;
        if (time < _nextLine)
        {
            return;
        }

        EPersonality personality = Bot.Info.Personality;
        if (personality == EPersonality.None || personality == EPersonality.Normal)
        {
            return;
        }

        if (!_killHandled && time - _lastKillTime <= KILL_WINDOW)
        {
            _killHandled = true;
            if (afterKill(personality))
            {
                return;
            }
        }
        _killHandled = true;

        ECombatDecision decision = Bot.Decision.CurrentCombatDecision;
        switch (decision)
        {
            case ECombatDecision.Retreat:
            case ECombatDecision.RunAway:
                retreating(personality);
                return;

            case ECombatDecision.RushEnemy:
            case ECombatDecision.MoveToEngage:
                pushing(personality);
                return;
        }

        if (holdingAngle())
        {
            holding(personality);
            return;
        }

        if (!Bot.HasEnemy)
        {
            banter(personality);
        }
    }

    private bool holdingAngle()
    {
        Enemy enemy = Bot.GoalEnemy;
        if (enemy == null || enemy.IsVisible || !enemy.Seen)
        {
            return false;
        }
        float sinceSeen = enemy.TimeSinceSeen;
        if (sinceSeen < HOLD_MIN_SINCE_SEEN || sinceSeen > HOLD_MAX_SINCE_SEEN)
        {
            return false;
        }
        return Bot.Player.MovementContext.Velocity.sqrMagnitude < STILL_SPEED_SQR;
    }

    private bool afterKill(EPersonality personality)
    {
        switch (personality)
        {
            case EPersonality.Chad:
                return say(0.3f, EPhraseTrigger.FriendlyFire, EPhraseTrigger.GoodWork);

            case EPersonality.GigaChad:
                return say(0.4f, EPhraseTrigger.GoodWork, EPhraseTrigger.OnGoodWork);

            case EPersonality.Wreckless:
                return say(0.4f, EPhraseTrigger.Provocation, EPhraseTrigger.Toxic);
        }
        return false;
    }

    private void holding(EPersonality personality)
    {
        if (Time.time < _nextHoldLine)
        {
            return;
        }
        bool said = false;
        switch (personality)
        {
            // Jumpy, reacts to a shot that hasn't come.
            case EPersonality.Timmy:
                said = say(0.35f, EPhraseTrigger.OnBeingHurt, EPhraseTrigger.OnBeingHurtDissapoinment);
                break;

            case EPersonality.Coward:
                said = say(0.25f, EPhraseTrigger.NeedHelp, EPhraseTrigger.OnYourOwn);
                break;

            case EPersonality.Chad:
            case EPersonality.GigaChad:
                said = say(0.2f, EPhraseTrigger.Provocation);
                break;

            case EPersonality.SnappingTurtle:
                said = say(0.2f, EPhraseTrigger.Warning, EPhraseTrigger.Stop);
                break;
        }
        _nextHoldLine = Time.time + (said ? Random.Range(20f, 40f) : 6f);
    }

    private void retreating(EPersonality personality)
    {
        if (personality == EPersonality.Coward || personality == EPersonality.Timmy)
        {
            say(0.3f, EPhraseTrigger.NeedHelp, EPhraseTrigger.OnBeingHurtDissapoinment);
        }
    }

    private void pushing(EPersonality personality)
    {
        if (personality == EPersonality.Wreckless || personality == EPersonality.GigaChad)
        {
            say(0.25f, EPhraseTrigger.Provocation, EPhraseTrigger.Gogogo);
        }
    }

    // Quiet moments with a squadmate nearby. Respects the Talkative toggles from the preset.
    private void banter(EPersonality personality)
    {
        if (Time.time < _nextBanter)
        {
            return;
        }
        if (!Bot.Talk.GroupTalk.FriendIsClose || !Bot.Talk.EnemyTalk.ShallBeChatty())
        {
            return;
        }
        _nextBanter = Time.time + Random.Range(45f, 90f);
        switch (personality)
        {
            case EPersonality.Chad:
                say(0.5f, EPhraseTrigger.FriendlyFire, EPhraseTrigger.GoodWork);
                break;

            case EPersonality.GigaChad:
                say(0.4f, EPhraseTrigger.Provocation, EPhraseTrigger.OnGoodWork);
                break;

            case EPersonality.Timmy:
                say(0.4f, EPhraseTrigger.OnBeingHurtDissapoinment);
                break;
        }
    }

    private bool say(float chance, params EPhraseTrigger[] phrases)
    {
        if (Random.value > chance || Bot.Talk.PersonalityLineBlocked())
        {
            return false;
        }
        EPhraseTrigger phrase = phrases[Random.Range(0, phrases.Length)];
        if (Bot.Talk.Say(phrase, null, true))
        {
            _nextLine = Time.time + MIN_GAP_BETWEEN_LINES;
            return true;
        }
        return false;
    }
}
