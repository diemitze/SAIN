using System.Collections.Generic;
using EFT;
using SAIN.Components;
using SAIN.Helpers;
using SAIN.SAINComponent.Classes.EnemyClasses;
using UnityEngine;

namespace SAIN.SAINComponent.Classes;

public class SAINBotLookClass : BotBase
{
    public SAINBotLookClass(BotComponent component)
        : base(component)
    {
        LookData = new LookAllData();
    }

    public readonly LookAllData LookData;

    // This (And the methods it calls) mirrors a large part of BSG's LookSensor
    // Look at that for potential changes between versions
    public int UpdateLook(float currentTime)
    {
        if (BotOwner.LeaveData == null || BotOwner.LeaveData.LeaveComplete)
        {
            return 0;
        }

        int numUpdated = UpdateLookForEnemies(LookData, currentTime, Bot);
        UpdateLookData(LookData);
        return numUpdated;
    }

    public void UpdateLookData(LookAllData lookData)
    {
        for (int i = 0; i < lookData.ReportsData.Count; i++)
        {
            ReportAiData enemyVision = lookData.ReportsData[i];
            BotOwner.BotsGroup.ReportAboutEnemy(enemyVision.Enemy, enemyVision.VisibleOnlyBySence, BotOwner);
        }

        if (lookData.ReportsData.Count > 0)
        {
            BotOwner.Memory.SetLastTimeSeeEnemy();
        }

        if (lookData.ShallRecalcGoal)
        {
            //BotOwner.CalcGoal();
        }

        lookData.Reset();
    }

    private static int UpdateLookForEnemies(LookAllData lookAll, float currentTime, BotComponent bot)
    {
        int updated = 0;
        var lookSensor = bot.BotOwner.LookSensor;

        var transform = bot.Transform;
        Vector3 viewPosition = transform.EyePosition;
        var weaponRoot = transform.WeaponRoot;

        // Update look sensors fields since we are not calling the original botowner code that does this.
        // We should check for changes between tarkov updates.
        lookSensor._weaponRootPoint = weaponRoot;
        lookSensor._lookSensorShootPosition.UpdateShootPosition(weaponRoot);
        lookSensor.HeadPoint = viewPosition;

        lookAll.Reset();
        var enemies = bot.EnemyController.EnemiesArray;
        foreach (Enemy enemy in enemies)
        {
            if (enemy.ShallCheckLook(currentTime, out float deltaTime))
            {
                if (SainProfiler.SkipIdleLooks && TrySkipIdleLook(enemy, lookAll, bot.BotOwner))
                {
                    SainProfiler.Count(SainProfiler.Counter.LooksSkipped);
                }
                else
                {
                    enemy.EnemyInfo.CheckLookEnemy(lookAll, deltaTime);
                }
                SainProfiler.Count(SainProfiler.Counter.Looks);
                updated++;
            }
        }

        return updated;
    }

    /// <summary>
    /// EnemyInfo.CheckLookEnemy for an enemy that can't be seen and has no sight built up changes nothing, but still runs the
    /// whole visibility speed calc and every patch on it. This writes the few fields that call would write and returns true.
    /// Any doubt returns false and the real call runs.
    /// </summary>
    private static bool TrySkipIdleLook(Enemy enemy, LookAllData lookAll, BotOwner owner)
    {
        // Same gate as the CheckLineOfSight prefix. If it passes, EFT has raycasts to do.
        EnemyVisionClass vision = enemy.Vision;
        if (vision.Angles.CanBeSeen && vision.EnemyParts.CanBeSeen)
        {
            return false;
        }

        EnemyInfo info = enemy.EnemyInfo;
        if (info.IsVisible || info.GetType() != typeof(EnemyInfo))
        {
            return false;
        }

        // Recently seen enemies are still tracked by sense.
        if (!info.IsFullDisappear(owner) || !info.IsFullDissapearGreen(owner))
        {
            return false;
        }

        EnemyPartVision[] partVisions = enemy.EftPartVisions;
        for (int i = 0; i < partVisions.Length; i++)
        {
            EnemyPartVision partVision = partVisions[i];
            if (
                partVision.Visible
                || partVision.VisibilityLevel > 0f
                || partVision.VisibilityDuration > 0f
                || (partVision._isGreen && partVision._greenTransparent)
            )
            {
                return false;
            }
        }

        if (info.Person?.Transform?.Original == null)
        {
            return true;
        }

        info.Direction = info.CurrPosition - owner.Transform.position;
        info.Distance = info.Direction.magnitude;
        if (info.Distance < lookAll.MinDistance)
        {
            lookAll.MinDistance = info.Distance;
        }
        info.UpdatePartsLODSet();

        HashSet<BodyPartType> activeParts = info.AllActiveParts;
        if (info._forceHeadCheck && !activeParts.Contains(BodyPartType.head))
        {
            ResetIdlePart(info, BodyPartType.head, owner);
        }
        foreach (BodyPartType partType in activeParts)
        {
            ResetIdlePart(info, partType, owner);
        }

        EnemyVision enemyVision = info._enemyVision;
        enemyVision.VisibleType = EEnemyPartVisibleType.NotVisible;
        enemyVision.CanShoot = false;
        enemyVision.VisibilityLevel = 0f;
        info.SetCanShoot(false);
        info.SetVisible(false);
        info.SetVisibleType(EEnemyPartVisibleType.NotVisible);
        info.PrevIsVisible(false);
        return true;
    }

    private static void ResetIdlePart(EnemyInfo info, BodyPartType partType, BotOwner owner)
    {
        EnemyPartVision partVision = info._allPartsVision[partType];
        partVision.BotToTargetHit = default;
        partVision.HasLineOfSight = false;
        partVision.VisibilityDuration = 0f;
        partVision.VisibilityLevel = 0f;
        partVision.VisibleType = EEnemyPartVisibleType.NotVisible;
        // Parts are shared by everyone looking at this enemy, the real call clears CanShoot here too.
        info._allParts[partType].CheckCanShoot(owner, partVision, info.CheckPartCanShootOnlyIfVisible);
    }
}
