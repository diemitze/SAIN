using UnityEngine;

namespace SAIN.Layers.Combat.Solo.Cover;

/// <summary>
/// Picks how a bot in cover peeks so the timing and pattern change from one peek to the next.
/// </summary>
public class PeekPlanner
{
    public enum PeekStyle
    {
        Shoulder,
        Quick,
        Fake,
        Patient,
    }

    public PeekStyle Current { get; private set; } = PeekStyle.Shoulder;

    // 0 = no fake, 1 = fake lean out, 2 = real lean due
    public int FakeStage { get; set; }

    public void Choose(bool baiting)
    {
        PeekStyle previous = Current;
        for (int i = 0; i < 4; i++)
        {
            Current = Roll(baiting);
            if (Current != previous)
            {
                break;
            }
        }
        FakeStage = Current == PeekStyle.Fake ? 1 : 0;
    }

    private static PeekStyle Roll(bool baiting)
    {
        float fake = baiting ? 50f : 25f;
        float roll = Random.Range(0f, 100f);
        if (roll < fake)
        {
            return PeekStyle.Fake;
        }
        roll -= fake;
        if (roll < 25f)
        {
            return PeekStyle.Quick;
        }
        if (roll < 40f)
        {
            return PeekStyle.Patient;
        }
        return PeekStyle.Shoulder;
    }

    /// <summary> How long the lean stays out. </summary>
    public float LeanTime()
    {
        return Current switch
        {
            PeekStyle.Quick => Random.Range(0.4f, 0.8f),
            PeekStyle.Fake => FakeStage == 1 ? Random.Range(0.25f, 0.4f) : Random.Range(0.8f, 1.6f),
            _ => Random.Range(0.8f, 2f),
        };
    }

    /// <summary> How long the bot stays behind cover before the next lean. </summary>
    public float RestTime(bool baiting)
    {
        float time = Current switch
        {
            PeekStyle.Quick => Random.Range(0.5f, 1.5f),
            PeekStyle.Fake => FakeStage == 1 ? Random.Range(0.45f, 0.9f) : Random.Range(0.75f, 2f),
            PeekStyle.Patient => Random.Range(2.5f, 5f),
            _ => Random.Range(0.75f, 2.5f),
        };
        return baiting ? Mathf.Min(time, 2f) : time;
    }
}
