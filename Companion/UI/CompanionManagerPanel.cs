using System.Collections.Generic;
using Microsoft.Xna.Framework;
using MoreAIPlayer.Companion.Commands;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.Audio;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.Localization;

namespace MoreAIPlayer.Companion.UI;

public static class CompanionManagerPanel
{
    private const int BorderThick = 2;

    // Rendering still runs every frame. Rebuilding a dressed Player (including mod reset,
    // dye and equipment hooks) only needs to run ten times per game second.
    private const ulong PreviewRefreshTicks = 6;
    private sealed class PreviewState
    {
        internal readonly Player Player = new();
        internal Player Source;
        internal ulong NextRefresh;
    }
    private static readonly Dictionary<int, PreviewState> PreviewsBySlot = [];
    private static readonly List<CompanionInstance> QuickEntries = [];
    private static readonly List<CompanionInstance> QuickOrdinaryEntries = [];
    private static readonly List<(Rectangle Area, CompanionInstance Instance)> QuickPreviewDraws = [];
    private static readonly HashSet<int> PreviewSlots = [];
    private static readonly List<int> StalePreviewSlots = [];
    private static bool open;
    private static bool fadeOut;
    private static float opacity;
    private static readonly HashSet<int> selected = [];
    private static int page;
    private static int lastQuickHoveredSlot = -1;
    private static bool quickPreviewRenderingDisabled;
    private static bool quickPointerDown;
    private static bool quickDragging;
    private static int quickPressedSlot = -1;
    private static Vector2 quickPressPosition;
    private static Vector2 quickDragOffset;
    private static Vector2 quickDragAnchor;
    private static Vector2 quickDragViewport;

    public static bool IsOpen => open && !fadeOut;

    internal static int[] SelectedIds(Player owner, bool activeOnly = true)
    {
        if (selected.Count == 0 && activeOnly)
            return CompanionSquad.ActiveIds(owner);
        return CompanionSquad.Profiles(owner).FindAll(profile => selected.Contains(profile.Id) &&
            (!activeOnly || CompanionSquad.Find(owner, profile.Id) is not null)).ConvertAll(profile => profile.Id).ToArray();
    }

    internal static void SelectActive(Player owner)
    {
        selected.Clear();
        selected.UnionWith(CompanionSquad.ActiveIds(owner));
    }

    internal static void InvalidatePreview(int slot)
    {
        PreviewsBySlot.Remove(slot);
        quickPreviewRenderingDisabled = false;
    }

    public static void Open()
    {
        if (!CompanionRuntimePolicy.CanRunCompanionUI)
        {
            CompanionSquad.Report("SingleplayerOnly");
            return;
        }
        PhantomCommandWheel.Close();
        HunterConfigPanel.CloseInstant();
        PlayerScaleMatrixPanel.CloseInstant();
        CompanionUISystem.Close();
        if (!open)
            opacity = 0f;
        open = true;
        fadeOut = false;
        SoundEngine.PlaySound(SoundID.MenuOpen with { Volume = 0.6f });
    }

    public static void StartClose()
    {
        if (!open || fadeOut)
            return;
        fadeOut = true;
        SoundEngine.PlaySound(SoundID.MenuClose with { Volume = 0.55f });
    }

    public static void CloseInstant()
    {
        open = false;
        fadeOut = false;
        opacity = 0f;
        selected.Clear();
        page = 0;
        lastQuickHoveredSlot = -1;
        EndQuickDrag();
        PreviewsBySlot.Clear();
        QuickEntries.Clear();
        QuickOrdinaryEntries.Clear();
        QuickPreviewDraws.Clear();
        PreviewSlots.Clear();
        StalePreviewSlots.Clear();
    }

    /// <summary>
    /// Persistent top-centre matrix. It gives every summoned companion a stable click target,
    /// so opening a loadout never depends on catching a moving character in the world.
    /// </summary>
    public static void DrawQuickAccessBar() =>
        CompanionFaultGuard.RunDrawQuiet("companion quick access bar", DrawQuickAccessBarCore);

    private static void DrawQuickAccessBarCore()
    {
        if (Main.gameMenu || Main.dedServ || Main.netMode != NetmodeID.SinglePlayer ||
            Main.hideUI || Main.mapFullscreen)
        {
            lastQuickHoveredSlot = -1;
            EndQuickDrag();
            return;
        }

        List<CompanionInstance> entries = CollectQuickEntries();
        if (entries.Count == 0)
        {
            lastQuickHoveredSlot = -1;
            EndQuickDrag();
            QuickOrdinaryEntries.Clear();
            QuickPreviewDraws.Clear();
            PreviewsBySlot.Clear();
            return;
        }
        List<CompanionInstance> ordinaryEntries = QuickOrdinaryEntries;
        ordinaryEntries.Clear();
        bool hideOrdinaryQuickBar = MoreAIPlayerClientConfig.Current?.HideCompanionQuickBar == true;
        foreach (CompanionInstance entry in entries)
            if (!hideOrdinaryQuickBar && !entry.IsAutoIdentity)
                ordinaryEntries.Add(entry);
        PruneStalePreviews(ordinaryEntries);

        const int cellSize = 54;
        const int gap = 6;
        const int sideMargin = 24;
        // This interface layer already runs under PlayerInput.SetZoom_UI: both the
        // viewport and mouse are UI coordinates. Scaling either again separates hits from art.
        Vector2 viewport = new(Main.screenWidth, Main.screenHeight);
        Vector2 mouse = Main.MouseScreen;
        Rectangle mouseRect = new((int)mouse.X, (int)mouse.Y, 2, 2);
        bool canUseQuickBar = !IsOpen && !PhantomCommandWheel.Active;
        bool leftClick = canUseQuickBar && Main.mouseLeft && Main.mouseLeftRelease;
        int hoveredSlot = -1;
        var previewDraws = QuickPreviewDraws;
        previewDraws.Clear();

        CompanionInstance automation = entries.Find(entry => entry.IsAutoIdentity);
        if (automation is null && ordinaryEntries.Count == 0)
        {
            EndQuickDrag();
            return;
        }
        int maxColumns = System.Math.Max(1, ((int)viewport.X - sideMargin * 2 + gap) / (cellSize + gap));
        int columns = System.Math.Min(ordinaryEntries.Count, maxColumns);
        int rows = columns == 0 ? 0 : (ordinaryEntries.Count + columns - 1) / columns;
        Vector2 groupSize = new(
            System.Math.Max(automation is null ? 0 : 174, columns * (cellSize + gap) - (columns > 0 ? gap : 0)),
            (automation is null ? 0 : 34 + (rows > 0 ? gap : 0)) + rows * (cellSize + gap) - (rows > 0 ? gap : 0));
        Vector2 anchor = CompanionQuickBarPosition.ClampAnchor(
            quickDragging ? quickDragAnchor : CompanionQuickBarPosition.GetAnchor(viewport), groupSize, viewport);
        Rectangle groupBounds = new((int)(anchor.X - groupSize.X * 0.5f), (int)anchor.Y, (int)groupSize.X, (int)groupSize.Y);
        int releasedClickSlot = -1;
        bool canDrag = MoreAIPlayerClientConfig.Current?.AllowDraggingCompanionTabs == true;
        if (!canDrag)
            EndQuickDrag();
        else
        {
            if (leftClick && groupBounds.Contains(mouse.ToPoint()))
            {
                quickPointerDown = true;
                quickDragging = false;
                quickPressPosition = mouse;
                quickDragOffset = mouse - anchor;
                quickPressedSlot = -1;
                Main.mouseLeftRelease = false;
            }
            if (quickPointerDown)
            {
                quickDragViewport = viewport;
                ClaimQuickAccessMouse();
                if (Main.mouseLeft)
                {
                    if (Vector2.DistanceSquared(mouse, quickPressPosition) >= 36f)
                        quickDragging = true;
                    if (quickDragging)
                    {
                        anchor = CompanionQuickBarPosition.ClampAnchor(mouse - quickDragOffset, groupSize, viewport);
                        quickDragAnchor = anchor;
                    }
                }
                else
                {
                    if (!quickDragging)
                        releasedClickSlot = quickPressedSlot;
                    EndQuickDrag();
                }
            }
            leftClick = false;
        }
        int top = (int)anchor.Y;
        int ordinaryTop = top;
        if (automation is not null)
        {
            const int automationWidth = 174;
            const int automationHeight = 34;
            Rectangle tab = new((int)anchor.X - automationWidth / 2, top,
                automationWidth, automationHeight);
            DrawAutomationQuickTab(tab, automation, tab.Intersects(mouseRect));
            if (tab.Intersects(mouseRect))
            {
                hoveredSlot = automation.Slot;
                ClaimQuickAccessMouse();
                if (quickPointerDown && !quickDragging && quickPressedSlot < 0)
                    quickPressedSlot = automation.Slot;
                if (canUseQuickBar && (leftClick || releasedClickSlot == automation.Slot))
                    OpenQuickAccess(automation.Slot);
            }
            ordinaryTop = tab.Bottom + gap;
        }

        for (int i = 0; i < ordinaryEntries.Count; i++)
        {
            int row = i / columns;
            int column = i % columns;
            int entriesInRow = System.Math.Min(columns, ordinaryEntries.Count - row * columns);
            int rowWidth = entriesInRow * cellSize + (entriesInRow - 1) * gap;
            int rowLeft = (int)anchor.X - rowWidth / 2;
            Rectangle cell = new(
                rowLeft + column * (cellSize + gap),
                ordinaryTop + row * (cellSize + gap),
                cellSize,
                cellSize);

            CompanionInstance companion = ordinaryEntries[i];
            if (companion?.Entity is null || !companion.Entity.active)
                continue;
            bool hovered = cell.Intersects(mouseRect);
            bool selected = CompanionUISystem.IsOpen && CompanionUISystem.TargetSlot == companion.Slot;
            Color back = hovered ? new Color(56, 72, 90, 235) : new Color(24, 31, 42, 220);
            Color border = selected ? new Color(100, 255, 170)
                : hovered ? new Color(145, 215, 255)
                : new Color(76, 94, 116);
            DrawRect(cell, back);
            DrawBorder(cell, border, selected ? 3 : 2);

            int maxLife = System.Math.Max(1, companion.Entity.statLifeMax2);
            float lifeRatio = MathHelper.Clamp(companion.Entity.statLife / (float)maxLife, 0f, 1f);
            Rectangle lifeBack = new(cell.X + 4, cell.Bottom - 6, cell.Width - 8, 3);
            Rectangle lifeFill = new(lifeBack.X, lifeBack.Y, (int)(lifeBack.Width * lifeRatio), lifeBack.Height);
            DrawRect(lifeBack, new Color(10, 12, 16, 230));
            DrawRect(lifeFill, Color.Lerp(new Color(220, 65, 65), new Color(75, 220, 120), lifeRatio));

            previewDraws.Add((cell, companion));
            if (!hovered)
                continue;

            hoveredSlot = companion.Slot;
            ClaimQuickAccessMouse();
            if (quickPointerDown && !quickDragging && quickPressedSlot < 0)
                quickPressedSlot = companion.Slot;
            if (canUseQuickBar && (leftClick || releasedClickSlot == companion.Slot))
                OpenQuickAccess(companion.Slot);
        }

        DrawQuickPreviews(previewDraws);

        if (hoveredSlot >= 0 && !quickDragging)
        {
            CompanionInstance hovered = CompanionEntitySystem.GetBySlot(hoveredSlot);
            if (hovered?.Entity is not null && hovered.Entity.active)
            {
                string text = Language.GetTextValue(
                    "Mods.MoreAIPlayer.CompanionCommand.QuickAccess", hovered.Entity.name);
                if (canDrag)
                    text += "\n" + Language.GetTextValue("Mods.MoreAIPlayer.CompanionCommand.DragQuickAccess");
                Main.instance.MouseText(text);
            }
        }

        if (hoveredSlot >= 0 && hoveredSlot != lastQuickHoveredSlot)
            SoundEngine.PlaySound(SoundID.MenuTick with { Volume = 0.32f, Pitch = 0.22f });
        lastQuickHoveredSlot = hoveredSlot;
    }

    private static void DrawAutomationQuickTab(Rectangle tab, CompanionInstance companion, bool hovered)
    {
        bool selected = CompanionUISystem.IsOpen && CompanionUISystem.TargetSlot == companion.Slot;
        Color back = hovered ? new Color(35, 76, 94, 242) : new Color(17, 42, 55, 226);
        Color border = selected ? new Color(100, 255, 170)
            : hovered ? new Color(105, 225, 255)
            : new Color(58, 150, 185);
        DrawRect(tab, back);
        DrawBorder(tab, border, selected ? 3 : 2);

        string name = companion.Entity.name;
        Vector2 measured = FontAssets.MouseText.Value.MeasureString(name);
        float scale = System.Math.Min(0.76f, (tab.Width - 18f) / System.Math.Max(1f, measured.X));
        Vector2 textPosition = new(tab.Center.X - measured.X * scale * 0.5f,
            tab.Y + 5f - measured.Y * (0.76f - scale) * 0.1f);
        Utils.DrawBorderString(Main.spriteBatch, name, textPosition,
            hovered ? new Color(235, 252, 255) : new Color(195, 235, 246), scale);

        int maxLife = System.Math.Max(1, companion.Entity.statLifeMax2);
        float lifeRatio = MathHelper.Clamp(companion.Entity.statLife / (float)maxLife, 0f, 1f);
        Rectangle lifeBack = new(tab.X + 5, tab.Bottom - 6, tab.Width - 10, 3);
        Rectangle lifeFill = new(lifeBack.X, lifeBack.Y,
            (int)(lifeBack.Width * lifeRatio), lifeBack.Height);
        DrawRect(lifeBack, new Color(8, 13, 17, 235));
        DrawRect(lifeFill,
            Color.Lerp(new Color(220, 65, 65), new Color(75, 220, 120), lifeRatio));
    }

    private static void ClaimQuickAccessMouse()
    {
        Main.blockMouse = true;
        Main.LocalPlayer.mouseInterface = true;
        Main.LocalPlayer.controlUseItem = false;
    }

    private static void EndQuickDrag()
    {
        if (quickDragging)
            CompanionQuickBarPosition.Save(quickDragAnchor, quickDragViewport);
        quickPointerDown = false;
        quickDragging = false;
        quickPressedSlot = -1;
    }

    private static void OpenQuickAccess(int slot)
    {
        Main.mouseLeftRelease = false;
        Main.LocalPlayer.controlUseItem = false;
        CompanionUISystem.Open(slot);
        SoundEngine.PlaySound(SoundID.MenuOpen with { Volume = 0.55f, Pitch = 0.08f });
    }

    /// <summary>Runs inside an interface layer (UI scale batch): draws the panel and handles clicks.
    /// Fenced so a fault in panel drawing or click handling degrades to a missing panel for the
    /// frame instead of aborting the shared HUD interface layer.</summary>
    public static void DrawAndInteract() =>
        CompanionFaultGuard.RunDraw("companion manager panel", DrawAndInteractCore);

    private static void DrawAndInteractCore()
    {
        if (!open)
            return;
        if (Main.gameMenu || !CompanionRuntimePolicy.CanRunCompanionUI || Main.hideUI || Main.mapFullscreen)
        {
            StartClose();
            open = false;
            return;
        }

        opacity = MathHelper.Clamp(opacity + (fadeOut ? -0.18f : 0.22f), 0f, 1f);
        if (fadeOut && opacity <= 0f)
        {
            open = false;
            return;
        }

        Player owner = Main.LocalPlayer;
        List<CompanionProfile> profiles = CompanionSquad.Profiles(owner);
        profiles.Sort((first, second) => first.Id.CompareTo(second.Id));
        int width = System.Math.Min(536, Main.screenWidth - 24);
        if (width < 240)
            return;
        int rowCount = System.Math.Clamp((Main.screenHeight - 215) / 33, 1, 7);
        int pageCount = System.Math.Max(1, (profiles.Count + rowCount - 1) / rowCount);
        page = System.Math.Clamp(page, 0, pageCount - 1);
        int height = 158 + rowCount * 33;
        Rectangle panel = new((Main.screenWidth - width) / 2, (Main.screenHeight - height) / 2, width, height);
        bool left = Main.mouseLeft && Main.mouseLeftRelease && opacity >= 0.9f && !fadeOut;
        Point mouse = Main.MouseScreen.ToPoint();
        if (panel.Contains(mouse))
        {
            owner.mouseInterface = true;
            owner.controlUseItem = owner.controlUseTile = false;
            if (left)
                Main.mouseLeftRelease = false;
        }
        else if (left)
        {
            Main.mouseLeftRelease = false;
            StartClose();
            return;
        }

        DrawPanelBackground(panel, opacity);
        int x = panel.X + 12;
        int y = panel.Y + 9;
        int innerWidth = panel.Width - 24;
        Label(T("ManagerTitle"), x, y, innerWidth - 48, 0.98f);
        if (Button(new Rectangle(panel.Right - 45, y, 33, 24), "×", mouse, left))
        {
            StartClose();
            return;
        }

        Label(selected.Count > 0 ? R("Selected", selected.Count) : R("DefaultTargets"), x, y + 29, innerWidth, 0.78f);
        y += 56;
        if (profiles.Count == 0)
            Label(R("Empty"), x + 3, y + 5, innerWidth - 6, 0.8f);

        for (int row = 0; row < rowCount && page * rowCount + row < profiles.Count; row++)
        {
            CompanionProfile profile = profiles[page * rowCount + row];
            CompanionInstance active = CompanionSquad.Find(owner, profile.Id);
            Rectangle line = new(x, y + row * 33, innerWidth, 30);
            bool chosen = selected.Contains(profile.Id);
            DrawRect(line, (chosen ? new Color(39, 69, 75) : new Color(32, 42, 58)) * opacity);
            string state = active is null ? R("Stored") : active.Entity.dead ? R("Reviving") : R("Deployed");
            int action = System.Math.Min(72, innerWidth / 5);
            if (Button(new Rectangle(line.X, line.Y, 27, 30), chosen ? "✓" : "○", mouse, left))
            {
                if (!selected.Add(profile.Id))
                    selected.Remove(profile.Id);
            }
            Label(profile.Name + "  ·  " + state, line.X + 32, line.Y + 6, innerWidth - action * 2 - 44, 0.8f);
            if (Button(new Rectangle(line.Right - 2 * action - 4, line.Y, action, 30),
                R(active is null ? "Summon" : "Dismiss"), mouse, left))
            {
                if (active is null)
                    CompanionSquad.Summon(owner, profile.Id, owner.Center);
                else
                    CompanionEntitySystem.Dismiss(active.Slot);
            }
            if (Button(new Rectangle(line.Right - action, line.Y, action, 30), R("Gear"), mouse, left))
            {
                StartClose();
                CompanionUISystem.OpenProfile(profile.Id);
                return;
            }
        }

        y += rowCount * 33 + 2;
        Label(R("Page", page + 1, pageCount), x + 36, y + 3, 110, 0.72f);
        if (Button(new Rectangle(x, y, 31, 24), "<", mouse, left, page > 0))
            page--;
        if (Button(new Rectangle(x + 145, y, 31, 24), ">", mouse, left, page + 1 < pageCount))
            page++;
        if (Button(new Rectangle(panel.Right - 153, y, 66, 24), R("All"), mouse, left))
            SelectActive(owner);
        if (Button(new Rectangle(panel.Right - 82, y, 70, 24), R("Clear"), mouse, left))
            selected.Clear();

        int column = (innerWidth - 10) / 3;
        y += 29;
        if (Button(new Rectangle(x, y, column, 28), R("Create"), mouse, left))
        {
            int id = owner.GetModPlayer<CompanionPlayer>().CreateOrdinaryProfile().Id;
            selected.Clear();
            selected.Add(id);
            page = profiles.Count / rowCount;
        }
        if (Button(new Rectangle(x + column + 5, y, column, 28), R("SummonAt"), mouse, left))
        {
            int[] ids = SelectedIds(owner, activeOnly: false);
            StartClose();
            PhantomCommandWheel.BeginSummonPlacement(owner, ids);
        }
        if (Button(new Rectangle(x + 2 * (column + 5), y, column, 28), T("DismissAll"), mouse, left))
            CompanionSquad.Dismiss(owner, CompanionSquad.ActiveIds(owner));
        y += 32;
        if (Button(new Rectangle(x, y, column, 28), R("Modes"), mouse, left))
            PhantomCommandWheel.Open(PhantomCommandWheel.Page.Modes);
        if (Button(new Rectangle(x + column + 5, y, column, 28), R("Beacon"), mouse, left))
        {
            StartClose();
            PhantomCommandWheel.BeginWaypointPlacement(owner);
        }
        if (Button(new Rectangle(x + 2 * (column + 5), y, column, 28), R("Building"), mouse, left))
            PhantomCommandWheel.Open(PhantomCommandWheel.Page.Building);
    }

    private static bool Button(Rectangle area, string label, Point mouse, bool pressed, bool enabled = true)
    {
        bool hover = enabled && area.Contains(mouse);
        Color fill = hover ? new Color(61, 92, 110) : new Color(32, 51, 69);
        DrawRect(area, fill * opacity);
        DrawBorder(area, new Color(87, 122, 140) * opacity, 1);
        Label(label, area.X + 5, area.Y + 4, area.Width - 10, 0.76f, enabled);
        return hover && pressed;
    }

    private static void Label(string text, int x, int y, int width, float scale, bool enabled = true)
    {
        if (width <= 0)
            return;
        scale = System.Math.Min(scale, width / System.Math.Max(1f, FontAssets.MouseText.Value.MeasureString(text).X));
        Utils.DrawBorderString(Main.spriteBatch, text, new Vector2(x, y),
            (enabled ? new Color(223, 238, 244) : new Color(117, 131, 146)) * opacity, scale);
    }

    internal static string R(string key, params object[] args) => CompanionSquad.Text("Roster." + key, args);

    private static string T(string key, params object[] args) =>
        Language.GetTextValue($"Mods.MoreAIPlayer.CompanionUI.{key}", args);

    private static List<CompanionInstance> CollectQuickEntries()
    {
        List<CompanionInstance> entries = QuickEntries;
        entries.Clear();
        foreach (CompanionInstance instance in CompanionEntitySystem.LiveInstances)
        {
            if (instance is not null && instance.OwnerWhoAmI == Main.myPlayer &&
                instance.Entity is not null && instance.Entity.active)
                entries.Add(instance);
        }
        // The one automation identity owns the dedicated thin tab; ordinary companions keep
        // their stable profile order below it.
        entries.Sort((a, b) =>
        {
            int automationOrder = b.IsAutoIdentity.CompareTo(a.IsAutoIdentity);
            return automationOrder != 0 ? automationOrder : a.ProfileId.CompareTo(b.ProfileId);
        });
        return entries;
    }

    private static void PruneStalePreviews(List<CompanionInstance> entries)
    {
        if (PreviewsBySlot.Count == 0)
            return;
        // Linear membership check with reused storage; no per-frame lists or nested scan.
        PreviewSlots.Clear();
        foreach (CompanionInstance instance in entries)
            PreviewSlots.Add(instance.Slot);
        List<int> stale = StalePreviewSlots;
        stale.Clear();
        foreach (int slot in PreviewsBySlot.Keys)
        {
            if (!PreviewSlots.Contains(slot))
                stale.Add(slot);
        }
        foreach (int slot in stale)
            PreviewsBySlot.Remove(slot);
    }

    private static void DrawQuickPreviews(List<(Rectangle Area, CompanionInstance Instance)> previewDraws)
    {
        if (quickPreviewRenderingDisabled || previewDraws.Count == 0)
            return;

        SpriteBatch spriteBatch = Main.spriteBatch;
        try
        {
            spriteBatch.End();
            spriteBatch.Begin(SpriteSortMode.Immediate, BlendState.AlphaBlend, SamplerState.PointClamp,
                DepthStencilState.None, RasterizerState.CullCounterClockwise, null, Main.UIScaleMatrix);

            foreach ((Rectangle cell, CompanionInstance companion) in previewDraws)
            {
                if (companion?.Entity is null || !companion.Entity.active ||
                    !companion.TryGetContext(out Player owner, out CompanionProfile profile))
                    continue;

                Player preview = GetOrPreparePreview(companion, owner, profile);
                Vector2 drawTopLeft = new(
                    cell.Center.X - preview.width * 0.5f,
                    cell.Center.Y - preview.height * 0.5f - 1f);

                using (new Main.CurrentPlayerOverride(preview))
                {
                    Main.PlayerRenderer.DrawPlayer(Main.Camera, preview,
                        drawTopLeft + Main.screenPosition, 0f, Vector2.Zero, 0f, 0.85f);
                }
            }
        }
        catch (System.Exception exception)
        {
            // Modded armour/dyes can throw from PlayerRenderer. Keep the usable quick-access
            // buttons alive and stop retrying the optional portrait path every frame.
            quickPreviewRenderingDisabled = true;
            MoreAIPlayer.Instance?.Logger?.Error("[MoreAIPlayer] companion quick-access portrait rendering was disabled for this session.", exception);
        }
        finally
        {
            try
            {
                spriteBatch.End();
                spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, null, null, null, null, Main.UIScaleMatrix);
            }
            catch (System.Exception exception)
            {
                quickPreviewRenderingDisabled = true;
                MoreAIPlayer.Instance?.Logger?.Error("[MoreAIPlayer] failed to restore the UI sprite batch after a quick-access portrait.", exception);
            }
        }
    }

    private static Player GetOrPreparePreview(CompanionInstance instance, Player owner, CompanionProfile profile)
    {
        ulong now = Main.GameUpdateCount;
        if (!PreviewsBySlot.TryGetValue(instance.Slot, out PreviewState state) ||
            !ReferenceEquals(state.Source, instance.Entity))
        {
            state = new PreviewState { Source = instance.Entity };
            PreviewsBySlot[instance.Slot] = state;
        }
        Player preview = state.Player;

        using (new Main.CurrentPlayerOverride(preview))
        {
            if (now >= state.NextRefresh)
            {
                preview.whoAmI = -1;
                preview.name = instance.Entity.name;
                preview.dead = false;
                preview.direction = 1;
                preview.gravDir = 1f;
                preview.selectedItem = 0;
                preview.inventory[0].TurnToAir();
                profile.ApplyAppearanceTo(preview, owner);

                for (int i = 0; i < CompanionPlayer.ArmorSize; i++)
                {
                    preview.armor[i] = CompanionProfile.NormalizeEmptyEquipment(profile.Armor[i]).Clone();
                    preview.armor[10 + i] = CompanionProfile.NormalizeEmptyEquipment(profile.Vanity[i]).Clone();
                    preview.dye[i] = profile.Dyes[i].Clone();
                }

                preview.ResetEffects();
                preview.ResetVisibleAccessories();
                // Mirrors CompanionInstance.BindProfile: a locked accessory slot contributes nothing,
                // so the preview shows the same silhouette the live companion actually has.
                int unlockedAccessories = CompanionSlotRules.UnlockedAccessorySlots();
                for (int i = 0; i < CompanionPlayer.AccessorySize; i++)
                {
                    Item accessory = profile.AccessoryForSlot(i, unlockedAccessories);
                    preview.armor[3 + i] = accessory.Clone();
                    if (!accessory.IsAir)
                        preview.UpdateVisibleAccessory(3 + i, accessory);
                }

                preview.UpdateDyes();
                preview.PlayerFrame();
                // Advance only after successful preparation. A failed mod hook must not leave
                // a half-prepared portrait cached as a successfully refreshed one.
                state.NextRefresh = now + PreviewRefreshTicks;
            }

            preview.UpdateMiscCounter();
            // Same idle-walk cycle vanilla UICharacter uses for animated previews.
            int frame = (int)(Main.GlobalTimeWrappedHourly / 0.07f) % 14 + 6;
            preview.bodyFrame.Y = preview.legFrame.Y = preview.headFrame.Y = frame * 56;
            preview.WingFrame(wingFlap: false);
        }

        return preview;
    }

    private static void DrawPanelBackground(Rectangle area, float op)
    {
        DrawRect(area, new Color(14, 18, 26, 238) * op);
        DrawBorder(area, new Color(80, 96, 118) * op, BorderThick);
        DrawBorder(new Rectangle(area.X + 5, area.Y + 5, area.Width - 10, area.Height - 10),
            new Color(36, 46, 62, 200) * op, 1);
    }

    private static void DrawRect(Rectangle rectangle, Color color) =>
        Main.spriteBatch.Draw(TextureAssets.MagicPixel.Value, rectangle, color);

    private static void DrawBorder(Rectangle rectangle, Color color, int thickness)
    {
        DrawRect(new Rectangle(rectangle.X, rectangle.Y, rectangle.Width, thickness), color);
        DrawRect(new Rectangle(rectangle.X, rectangle.Bottom - thickness, rectangle.Width, thickness), color);
        DrawRect(new Rectangle(rectangle.X, rectangle.Y, thickness, rectangle.Height), color);
        DrawRect(new Rectangle(rectangle.Right - thickness, rectangle.Y, thickness, rectangle.Height), color);
    }
}
