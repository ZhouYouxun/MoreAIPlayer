using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using MoreAIPlayer.Companion.Building;
using Terraria;
using Terraria.Localization;

namespace MoreAIPlayer.Companion.Commands;

internal static class CompanionSquad
{
    internal static List<CompanionProfile> Profiles(Player owner)
    {
        CompanionPlayer data = owner.GetModPlayer<CompanionPlayer>();
        return data.Profiles.FindAll(data.IsOrdinaryProfile);
    }

    internal static CompanionInstance Find(Player owner, int profileId) =>
        CompanionEntitySystem.FindByProfile(owner.whoAmI, profileId);

    internal static void SummonNext(Player owner, Vector2 position)
    {
        List<CompanionProfile> profiles = Profiles(owner);
        CompanionProfile profile = profiles.Find(candidate => Find(owner, candidate.Id) is null);
        if (profile is null && profiles.Count == 0)
            profile = owner.GetModPlayer<CompanionPlayer>().CreateOrdinaryProfile();
        if (profile is null)
            Report("Roster.AllDeployed");
        else
            Summon(owner, profile.Id, position);
    }

    internal static void Summon(Player owner, int id, Vector2 position)
    {
        CompanionPlayer data = owner.GetModPlayer<CompanionPlayer>();
        CompanionProfile profile = data.GetProfile(id);
        if (!data.IsOrdinaryProfile(profile) || Find(owner, id) is not null)
            return;
        if (owner.slotsMinions + 1f > owner.maxMinions)
            Report("MinionSlotsFull");
        else if (!CompanionEntitySystem.Summon(owner, profile, position))
            Report("NoFreeSlot");
    }

    internal static void SummonSelected(Player owner, int[] ids, Vector2 position)
    {
        int remaining = (int)MathF.Floor(owner.maxMinions - owner.slotsMinions);
        CompanionPlayer data = owner.GetModPlayer<CompanionPlayer>();
        foreach (int id in ids)
        {
            CompanionProfile profile = data.GetProfile(id);
            if (!data.IsOrdinaryProfile(profile) || Find(owner, id) is not null)
                continue;
            if (remaining <= 0)
            {
                Report("MinionSlotsFull");
                break;
            }
            if (!CompanionEntitySystem.Summon(owner, profile, position))
            {
                Report("NoFreeSlot");
                break;
            }
            remaining--;
        }
    }

    internal static int[] ActiveIds(Player owner) =>
        Profiles(owner).FindAll(profile => Find(owner, profile.Id) is not null).ConvertAll(profile => profile.Id).ToArray();

    internal static void Dismiss(Player owner, int[] ids)
    {
        foreach (int id in ids)
        {
            CompanionInstance member = Find(owner, id);
            if (member is not null)
                CompanionEntitySystem.Dismiss(member.Slot);
        }
    }

    internal static void SetMode(Player owner, int[] ids, CompanionMode mode)
    {
        CompanionPlayer data = owner.GetModPlayer<CompanionPlayer>();
        foreach (int id in ids)
        {
            CompanionProfile profile = data.GetProfile(id);
            if (!data.IsOrdinaryProfile(profile))
                continue;
            if (!CompanionModeRules.IsAvailable(mode, profile))
            {
                Report("ModeUnavailable", profile.Name, CompanionModeRules.Name(mode), CompanionModeRules.RequirementText(mode));
                continue;
            }
            if (Find(owner, id) is CompanionInstance member)
                member.Brain.CancelWaypoint(member);
            profile.Mode = mode;
            profile.WheelCommandsActive = false;
            if (mode == CompanionMode.Mining)
                CompanionMiningSafety.NotifyFirstMiningTactic(owner);
        }
    }

    internal static void PlaceWaypoint(Player owner, int[] ids, Vector2 spot)
    {
        bool cancel = false;
        Vector2 marker = spot;
        foreach (int id in ids)
        {
            if (Find(owner, id) is CompanionInstance member &&
                (member.Waypoint ?? member.Brain.ReachedWaypoint) is Vector2 existing && Vector2.DistanceSquared(existing, spot) <= 48f * 48f)
            {
                cancel = true;
                marker = existing;
                break;
            }
        }
        foreach (int id in ids)
        {
            if (Find(owner, id) is not CompanionInstance member)
                continue;
            if (cancel)
                member.Brain.CancelWaypoint(member);
            else
            {
                member.Waypoint = spot;
                member.WaypointTimeLeft = CompanionInstance.WaypointLifetime;
            }
        }
        if (cancel)
            CompanionEntitySystem.SpawnRecallDustBurst(marker);
        else if (ids.Length > 0)
            CompanionEntitySystem.SpawnWaypointPing(spot);
    }

    internal static string BuildName(CompanionBuildMode mode) =>
        Text($"BuilderMode{mode}");

    internal static void AssignBuild(Player owner, int[] ids, CompanionBuildMode mode)
    {
        if (ids.Length == 0)
        {
            Report("Roster.SelectFirst");
            return;
        }
        CompanionPlayer data = owner.GetModPlayer<CompanionPlayer>();
        foreach (int id in ids)
        {
            CompanionProfile profile = data.GetProfile(id);
            if (data.IsOrdinaryProfile(profile))
                profile.WheelCommandsActive = false;
        }
        data.Builders = new HashSet<int>(ids);
        data.BuildMode = mode;
        CompanionBuildingSystem.CancelAll(owner);
        CompanionBuildingSystem.ResetSmartObservation(owner);
        Report("BuilderModeChanged", BuildName(mode), Text(data.BuildTacticActive ? "BuilderStateOn" : "BuilderStateOff"));
    }

    internal static void ToggleBuild(Player owner, int[] ids)
    {
        CompanionPlayer data = owner.GetModPlayer<CompanionPlayer>();
        if (data.BuildTacticActive)
        {
            data.BuildTacticActive = false;
            CompanionBuildingSystem.CancelAll(owner);
            Report("BuilderTacticOff", BuildName(data.BuildMode));
        }
        else if (ids.Length > 0 || data.Builders is { Count: > 0 })
        {
            if (data.Builders is null && ids.Length > 0)
                AssignBuild(owner, ids, data.BuildMode);
            data.BuildTacticActive = true;
            CompanionBuildingSystem.ResetSmartObservation(owner);
            Report("BuilderTacticOn", BuildName(data.BuildMode));
        }
        else
            Report("Roster.SelectFirst");
    }

    internal static string Text(string key, params object[] args) =>
        Language.GetTextValue($"Mods.MoreAIPlayer.CompanionCommand.{key}", args);

    internal static void Report(string key, params object[] args) =>
        Main.NewText(Text(key, args), new Color(164, 225, 230));
}
