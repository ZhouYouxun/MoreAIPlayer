using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MoreAIPlayer.Companion.Commands;
using MoreAIPlayer.Companion.Building;
using Terraria;
using Terraria.Audio;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.GameInput;
using Terraria.ModLoader;
using Terraria.Localization;

namespace MoreAIPlayer.Companion.UI;

/// <summary>
/// A click-to-open, player-centred command ring. The ring is assembled from narrow radial strips
/// rather than a square texture or a handful of divider lines: 24 strips per sector gives a real
/// circular silhouette while keeping the draw count fixed and small on every resolution.
/// </summary>
public static class PhantomCommandWheel
{
    private const float DesignedOuterRadius = 15f * 16f;
    private const float DesignedInnerRadius = 6.2f * 16f;
    private const int SamplesPerSector = 24;
    private const int RecallHoldTicks = 75;
    private const int TopSectorCount = 8;

    internal enum Page { Main, Modes, Building, Work, Orders }

    private static bool active;
    private static Page page;
    private static int hovered = -1;
    private static int lastHovered = -1;
    private static bool previousLeft;
    private static bool previousRight;
    private static int recallTicks;
    private static float openProgress;
    private static int[] placementTargets;
    private static bool placementSummon;
    private static readonly float[] HoverProgress = new float[TopSectorCount];
    private static readonly string[] MainLabels = ["Roster", "SummonAt", "HoldDismiss", "Beacon", "Modes", "Building", "Work", "All"];

    public static bool Active => active || placementTargets is not null;

    public static void Close()
    {
        active = false;
        placementTargets = null;
        hovered = lastHovered = -1;
        recallTicks = 0;
    }

    internal static void Open(Page destination = Page.Main)
    {
        CompanionManagerPanel.StartClose();
        HunterConfigPanel.CloseInstant();
        PlayerScaleMatrixPanel.CloseInstant();
        if (!active)
        {
            previousLeft = Main.mouseLeft;
            previousRight = Main.mouseRight;
            openProgress = 0.18f;
        }
        placementTargets = null;
        active = true;
        SetPage(destination);
        SoundEngine.PlaySound(SoundID.MenuOpen with { Volume = 0.6f });
    }

    private static void SetPage(Page destination)
    {
        page = destination;
        hovered = lastHovered = -1;
        recallTicks = 0;
        Array.Clear(HoverProgress, 0, HoverProgress.Length);
    }

    internal static void BeginSummonPlacement(Player owner, int[] ids) => BeginPlacement(ids, summon: true);

    internal static void BeginWaypointPlacement(Player owner)
    {
        int[] ids = CompanionManagerPanel.SelectedIds(owner);
        if (ids.Length > 0)
            BeginPlacement(ids, summon: false);
        else
            CompanionSquad.Report("Roster.SelectFirst");
    }

    private static void BeginPlacement(int[] ids, bool summon)
    {
        Close();
        Main.playerInventory = false;
        previousLeft = Main.mouseLeft;
        previousRight = Main.mouseRight;
        placementTargets = ids;
        placementSummon = summon;
    }

    public static void UpdateInput() =>
        CompanionFaultGuard.Run("phantom command wheel input", UpdateInputCore);

    private static void UpdateInputCore()
    {
        bool freshLeft = Main.mouseLeft && !previousLeft;
        bool freshRight = Main.mouseRight && !previousRight;
        previousLeft = Main.mouseLeft;
        previousRight = Main.mouseRight;

        if (Main.gameMenu || Main.dedServ)
        {
            Close();
            return;
        }

        Player owner = Main.LocalPlayer;
        if (MoreAIPlayer.CompanionWheelKeybind?.JustPressed == true)
        {
            if (Active)
                Close();
            else
            {
                Main.mapFullscreen = false;
                Main.hideUI = false;
                Open();
            }
            return;
        }

        if (!Active)
            return;

        owner.mouseInterface = true;
        Main.blockMouse = true;
        owner.controlUseItem = owner.controlUseTile = false;
        PlayerInput.LockVanillaMouseScroll("MoreAIPlayer: Phantom Command Wheel");

        if (freshRight)
        {
            Main.mouseRightRelease = false;
            if (active && page != Page.Main)
                SetPage(page == Page.Orders ? Page.Work : Page.Main);
            else
                Close();
            return;
        }

        if (placementTargets is not null)
        {
            if (freshLeft)
            {
                Main.mouseLeftRelease = false;
                CompletePlacement(owner);
            }
            return;
        }

        openProgress = MathHelper.Clamp(openProgress + 0.14f, 0f, 1f);
        hovered = HoveredSector(SectorCount());
        for (int i = 0; i < HoverProgress.Length; i++)
        {
            float targetHover = i == hovered ? 1f : 0f;
            HoverProgress[i] = MathHelper.Lerp(HoverProgress[i], targetHover, targetHover > 0f ? 0.34f : 0.22f);
        }
        if (hovered != lastHovered && hovered >= 0)
            SoundEngine.PlaySound(SoundID.MenuTick with { Volume = 0.32f, Pitch = 0.15f });
        lastHovered = hovered;

        if (page == Page.Main && hovered == 2 && Main.mouseLeft && CanIssueOrders(owner))
        {
            if (++recallTicks >= RecallHoldTicks)
            {
                CompanionSquad.Dismiss(owner, CompanionManagerPanel.SelectedIds(owner));
                SoundEngine.PlaySound(SoundID.Item6 with { Volume = 0.7f });
                Close();
            }
            return;
        }
        recallTicks = 0;

        if (!freshLeft || hovered < 0)
            return;

        Main.mouseLeftRelease = false;
        Activate(owner, hovered);
    }

    private static bool CanIssueOrders(Player owner) =>
        CompanionRuntimePolicy.CanRunSyntheticPlayers && owner is { active: true, dead: false };

    private static void CompletePlacement(Player owner)
    {
        int[] ids = placementTargets;
        bool summon = placementSummon;
        Close();
        if (!CanIssueOrders(owner))
            return;

        Vector2 position;
        PlayerInput.SetZoom_MouseInWorld();
        try
        {
            position = Main.MouseWorld;
        }
        finally
        {
            PlayerInput.SetZoom_UI();
        }

        if (!summon)
            CompanionSquad.PlaceWaypoint(owner, ids, position);
        else if (ids.Length == 0)
            CompanionSquad.SummonNext(owner, position);
        else
            CompanionSquad.SummonSelected(owner, ids, position);
    }

    private static int SectorCount() => page switch
    {
        Page.Main => TopSectorCount,
        Page.Modes => CompanionModeRules.WheelOrder.Length,
        Page.Building => BuildModes.Length + 1,
        Page.Work => CompanionCommandRules.WorkOrder.Length + 1,
        _ => 5
    };

    private static readonly CompanionBuildMode[] BuildModes =
        [CompanionBuildMode.SmartBuild, CompanionBuildMode.DefensiveBuild, CompanionBuildMode.BattlePlatform];

    private static CompanionProfile FirstTarget(Player owner, int[] ids) => ids.Length == 0 ? null :
        owner.GetModPlayer<CompanionPlayer>().GetProfile(ids[0]);

    private static void Activate(Player owner, int sector)
    {
        if (!CanIssueOrders(owner))
        {
            CompanionSquad.Report("SingleplayerOnly");
            return;
        }

        int[] ids = CompanionManagerPanel.SelectedIds(owner);
        if (page == Page.Main)
        {
            switch (sector)
            {
                case 0: CompanionManagerPanel.Open(); break;
                case 1: BeginSummonPlacement(owner, CompanionManagerPanel.SelectedIds(owner, activeOnly: false)); break;
                case 2: break;
                case 3: BeginWaypointPlacement(owner); break;
                case 4: SetPage(Page.Modes); break;
                case 5: SetPage(Page.Building); break;
                case 6: SetPage(Page.Work); break;
                case 7: CompanionManagerPanel.SelectActive(owner); break;
            }
            return;
        }

        if (page == Page.Building && sector == BuildModes.Length)
        {
            CompanionSquad.ToggleBuild(owner, ids);
            Close();
            return;
        }

        if (ids.Length == 0)
        {
            CompanionSquad.Report("Roster.SelectFirst");
            return;
        }

        switch (page)
        {
            case Page.Modes:
                CompanionSquad.SetMode(owner, ids, CompanionModeRules.WheelOrder[sector]);
                Close();
                break;
            case Page.Building:
                CompanionSquad.AssignBuild(owner, ids, BuildModes[sector]);
                SetPage(Page.Building);
                break;
            case Page.Work:
                if (sector < CompanionCommandRules.WorkOrder.Length)
                    ApplyAdvanced(owner, ids, sector, changeWork: true);
                SetPage(Page.Orders);
                break;
            case Page.Orders:
                ApplyAdvanced(owner, ids, sector, changeWork: false);
                Close();
                break;
        }
    }

    private static void ApplyAdvanced(Player owner, int[] ids, int sector, bool changeWork)
    {
        CompanionPlayer data = owner.GetModPlayer<CompanionPlayer>();
        CompanionWorkMode displayedWork = FirstTarget(owner, ids).WorkMode;
        if (!changeWork && sector >= CompanionCommandRules.CommandCount(displayedWork))
            return;

        var builders = new System.Collections.Generic.HashSet<int>();
        foreach (int id in ids)
        {
            CompanionProfile profile = data.GetProfile(id);
            CompanionInstance companion = CompanionSquad.Find(owner, id);
            if (changeWork)
                CompanionCommandRules.SelectWorkMode(profile, CompanionCommandRules.WorkOrder[sector], owner, companion);
            else if (profile.WorkMode == displayedWork)
                CompanionCommandRules.ApplyCommand(profile, sector, owner, companion);
            else
                continue;

            if (profile.WorkMode == CompanionWorkMode.Building && profile.BuildingCommand != BuildingCommand.Destruction)
                builders.Add(id);
        }
        if (builders.Count > 0)
        {
            data.Builders = builders;
            CompanionBuildingSystem.CancelAll(owner);
            CompanionBuildingSystem.ResetSmartObservation(owner);
        }
    }

    private static int HoveredSector(int count)
    {
        Vector2 delta = Main.MouseScreen - WheelCenter();
        float distance = delta.Length();
        float outer = OuterRadius();
        float inner = InnerRadius();
        if (distance < inner || distance > outer)
            return -1;

        // Rotate so sector zero is centred at twelve o'clock, then walk clockwise.
        float angle = MathF.Atan2(delta.Y, delta.X) + MathHelper.PiOver2;
        if (angle < 0f)
            angle += MathHelper.TwoPi;
        float sectorAngle = MathHelper.TwoPi / count;
        return (int)MathF.Floor((angle + sectorAngle * 0.5f) / sectorAngle) % count;
    }

    public static void Draw() => CompanionFaultGuard.RunDraw("phantom command wheel", DrawCore);

    private static void DrawCore()
    {
        if (placementTargets is not null)
        {
            DrawCenteredFit(R(placementSummon ? "PlaceSummon" : "PlaceBeacon"),
                Main.MouseScreen + new Vector2(0, -28), Color.White, 0.84f, Main.screenWidth - 20);
            return;
        }
        if (!active)
            return;
        Player owner = Main.LocalPlayer;
        int[] ids = CompanionRuntimePolicy.CanRunSyntheticPlayers ? CompanionManagerPanel.SelectedIds(owner) : [];
        CompanionProfile profile = FirstTarget(owner, ids);
        int count = SectorCount();
        Vector2 center = WheelCenter();
        float reveal = MathHelper.SmoothStep(0f, 1f, openProgress);
        float revealScale = MathHelper.Lerp(0.86f, 1f, reveal);
        float opacity = MathHelper.Lerp(0.25f, 1f, reveal);
        float inner = InnerRadius() * revealScale;
        float outer = OuterRadius() * revealScale;
        float sectorAngle = MathHelper.TwoPi / count;

        DrawCircle(center, outer + 7f, new Color(45, 145, 190, 75) * opacity, 5f, 192);

        for (int sector = 0; sector < count; sector++)
        {
            Color tint = SectorTint(sector);
            float hover = HoverProgress[sector];
            Color fill = Color.Lerp(new Color(13, 20, 34, 215), tint, 0.20f + hover * 0.40f) * opacity;
            float sectorInner = inner - hover * 4f;
            float sectorOuter = outer + hover * 8f;
            const float angularGap = 0.012f;
            DrawFilledSector(center, sectorInner, sectorOuter,
                -MathHelper.PiOver2 + sector * sectorAngle - sectorAngle * 0.5f + angularGap,
                sectorAngle - angularGap * 2f, fill);
            if (hover > 0.02f)
            {
                DrawFilledSector(center, sectorOuter - 5f, sectorOuter,
                    -MathHelper.PiOver2 + sector * sectorAngle - sectorAngle * 0.5f + angularGap,
                    sectorAngle - angularGap * 2f, Color.Lerp(tint, Color.White, 0.28f) * (hover * opacity));
            }
        }

        DrawCircle(center, outer, new Color(155, 220, 245, 230) * opacity, 3f, 192);
        DrawCircle(center, inner, new Color(85, 135, 175, 235) * opacity, 3f, 128);
        for (int i = 0; i < count; i++)
        {
            float angle = -MathHelper.PiOver2 + i * sectorAngle - sectorAngle * 0.5f;
            Vector2 direction = angle.ToRotationVector2();
            DrawLine(center + direction * inner, center + direction * outer,
                new Color(92, 126, 160, 170) * opacity, 1.5f);

            float centerAngle = -MathHelper.PiOver2 + i * sectorAngle;
            Vector2 tickDirection = centerAngle.ToRotationVector2();
            DrawLine(center + tickDirection * (outer + 3f), center + tickDirection * (outer + 10f),
                SectorTint(i) * opacity, 2.5f);
        }

        for (int sector = 0; sector < count; sector++)
        {
            float angle = -MathHelper.PiOver2 + sector * sectorAngle;
            float hover = HoverProgress[sector];
            Vector2 labelPosition = center + angle.ToRotationVector2() *
                ((inner + outer) * 0.5f + hover * 4f);
            string label = SectorLabel(owner, profile, sector);
            float maxWidth = MathF.Max(72f, 2f * ((inner + outer) * 0.5f) * MathF.Sin(sectorAngle * 0.37f));
            DrawCenteredFit(label, labelPosition,
                Color.Lerp(Color.White, SectorTint(sector), 0.42f - hover * 0.30f) * opacity,
                0.84f + hover * 0.05f, maxWidth);
        }

        DrawFilledSector(center, 0f, inner - 5f, 0f, MathHelper.TwoPi,
            new Color(8, 14, 25, 246) * opacity, 144);
        DrawCircle(center, inner - 5f, new Color(145, 220, 225) * (0.55f * opacity), 2.5f, 128);
        int staffType = ModContent.ItemType<Content.PhantomStaff>();
        Main.instance.LoadItem(staffType);
        Texture2D staffTexture = TextureAssets.Item[staffType].Value;
        Main.spriteBatch.Draw(staffTexture, center + new Vector2(0f, -34f), null, Color.White * opacity,
            0f, staffTexture.Size() * 0.5f, 0.72f, SpriteEffects.None, 0f);
        string title = ids.Length switch { 0 => R("NoTargets"), 1 => profile.Name, _ => R("Selected", ids.Length) };
        string subtitle = page switch
        {
            Page.Modes => R("Modes"),
            Page.Building => CompanionSquad.BuildName(owner.GetModPlayer<CompanionPlayer>().BuildMode),
            Page.Work => R("Work"),
            Page.Orders when profile is not null => CompanionCommandRules.WorkName(profile.WorkMode),
            _ => R("RightClose")
        };
        DrawCenteredFit(title, center + new Vector2(0f, -5f), Color.White * opacity, 0.9f, (inner - 18f) * 1.7f);
        DrawCenteredFit(subtitle, center + new Vector2(0f, 20f), new Color(145, 220, 225) * opacity,
            0.67f, (inner - 16f) * 1.72f);

        if (page == Page.Main && hovered == 2)
        {
            float progress = MathHelper.Clamp(recallTicks / (float)RecallHoldTicks, 0f, 1f);
            Rectangle back = new((int)(center.X - 58f), (int)(center.Y + 36f), 116, 8);
            Rectangle fill = new(back.X + 1, back.Y + 1, (int)((back.Width - 2) * progress), back.Height - 2);
            Main.spriteBatch.Draw(TextureAssets.MagicPixel.Value, back, new Color(8, 12, 20, 230) * opacity);
            Main.spriteBatch.Draw(TextureAssets.MagicPixel.Value, fill, new Color(255, 105, 105, 240) * opacity);
            DrawCenteredFit(T("WheelHoldRecall"), center + new Vector2(0f, 51f),
                new Color(255, 175, 165) * opacity, 0.62f, inner * 1.55f);
        }
    }

    private static string SectorLabel(Player owner, CompanionProfile profile, int sector) => page switch
    {
        Page.Main => R(MainLabels[sector]),
        Page.Modes => CompanionModeRules.Name(CompanionModeRules.WheelOrder[sector]),
        Page.Building => sector < BuildModes.Length ? CompanionSquad.BuildName(BuildModes[sector]) :
            R(owner.GetModPlayer<CompanionPlayer>().BuildTacticActive ? "StopBuild" : "StartBuild"),
        Page.Work => sector < CompanionCommandRules.WorkOrder.Length
            ? CompanionCommandRules.WorkName(CompanionCommandRules.WorkOrder[sector]) : R("Orders"),
        _ => profile is null ? R("SelectFirst") : CompanionCommandRules.CommandName(profile, sector)
    };

    private static Color SectorTint(int sector) => page switch
    {
        Page.Modes => CompanionModeRules.Tint(CompanionModeRules.WheelOrder[sector]),
        Page.Work when sector < CompanionCommandRules.WorkOrder.Length =>
            CompanionCommandRules.WorkTint(CompanionCommandRules.WorkOrder[sector]),
        Page.Main when sector == 2 => new Color(245, 100, 100),
        Page.Main when sector == 3 => new Color(245, 207, 115),
        _ => new Color(120, 205, 245)
    };

    private static void DrawFilledSector(Vector2 center, float inner, float outer,
        float startAngle, float angleSpan, Color color, int samples = SamplesPerSector)
    {
        float step = angleSpan / samples;
        float width = outer * step + 1.5f;
        for (int i = 0; i < samples; i++)
        {
            float angle = startAngle + (i + 0.5f) * step;
            Vector2 direction = angle.ToRotationVector2();
            DrawLine(center + direction * inner, center + direction * outer, color, width);
        }
    }

    private static void DrawCircle(Vector2 center, float radius, Color color, float width, int samples)
    {
        Vector2 previous = center + new Vector2(radius, 0f);
        for (int i = 1; i <= samples; i++)
        {
            Vector2 next = center + (MathHelper.TwoPi * i / samples).ToRotationVector2() * radius;
            DrawLine(previous, next, color, width);
            previous = next;
        }
    }

    private static void DrawLine(Vector2 start, Vector2 end, Color color, float width)
    {
        Vector2 delta = end - start;
        float length = delta.Length();
        if (length <= 0.01f || width <= 0f)
            return;

        // MagicPixel is not guaranteed to have a native size of exactly 1x1. Scaling it by the
        // desired pixel length therefore multiplies the result by the texture's own dimensions,
        // which was what produced full-screen rays. A destination rectangle gives an absolute
        // on-screen length and thickness regardless of the backing texture size.
        Rectangle destination = new(
            (int)MathF.Round(start.X),
            (int)MathF.Round(start.Y),
            Math.Max(1, (int)MathF.Ceiling(length)),
            Math.Max(1, (int)MathF.Ceiling(width)));
        Main.spriteBatch.Draw(TextureAssets.MagicPixel.Value, destination, null, color,
            delta.ToRotation(), Vector2.Zero, SpriteEffects.None, 0f);
    }

    private static void DrawCenteredFit(string text, Vector2 center, Color color, float desiredScale, float maxWidth)
    {
        Vector2 rawSize = FontAssets.MouseText.Value.MeasureString(text);
        float scale = MathF.Min(desiredScale, maxWidth / MathF.Max(1f, rawSize.X));
        Vector2 size = rawSize * scale;
        Utils.DrawBorderString(Main.spriteBatch, text, center - size * 0.5f, color, scale);
    }

    private static Vector2 WheelCenter()
    {
        float margin = OuterRadius() + 11f;
        Vector2 center = Vector2.Transform(Main.LocalPlayer.Center - Main.screenPosition,
            Main.GameViewMatrix.TransformationMatrix) / Main.UIScale;
        return new Vector2(MathHelper.Clamp(center.X, margin, Math.Max(margin, Main.screenWidth - margin)),
            MathHelper.Clamp(center.Y, margin, Math.Max(margin, Main.screenHeight - margin)));
    }

    private static float RadiusScale() => MathHelper.Clamp(
        MathF.Min(Main.screenWidth, Main.screenHeight) / (DesignedOuterRadius * 2f + 36f), 0.62f, 1f);
    private static float OuterRadius() => DesignedOuterRadius * RadiusScale();
    private static float InnerRadius() => DesignedInnerRadius * RadiusScale();
    private static string R(string key, params object[] args) => CompanionManagerPanel.R(key, args);

    private static string T(string key, params object[] args) =>
        Language.GetTextValue($"Mods.MoreAIPlayer.CompanionCommand.{key}", args);
}
