using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using MoreAIPlayer.Companion.Commands;
using MoreAIPlayer.Companion.UI;
using Terraria;
using Terraria.Audio;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace MoreAIPlayer.Companion.Content;

/// <summary>
/// Opens the owner roster and retains legacy item data until migration.
/// </summary>
public sealed class PhantomStaff : ModItem
{
    private const float MaximumSummonDistance = 12f * 16f;
    // Terraria packets use an unsigned-short length. Leave room for the item header, strings,
    // prefix and any GlobalItem payloads instead of trying to fill the entire 65,535-byte packet.
    private const int MaximumNetworkSnapshotBytes = 48 * 1024;
    private const int MaximumDecompressedSnapshotBytes = 2 * 1024 * 1024;
    private int profileId = -1;
    private string staffIdentity = string.Empty;
    private string boundOwnerIdentity = string.Empty;
    private string boundOwnerName = string.Empty;
    private int staffNumber;
    private TagCompound profileSnapshot;
    private byte[] cachedNetworkSnapshot;
    private bool snapshotWarningLogged;
    private ulong nextLegacyCheck;

    protected override bool CloneNewInstances => true;

    public override void SetStaticDefaults() => ItemID.Sets.GamepadWholeScreenUseRange[Type] = true;

    public override void SetDefaults()
    {
        Item.width = 58;
        Item.height = 26;
        Item.useStyle = ItemUseStyleID.Swing;
        Item.useTurn = true;
        Item.useAnimation = 24;
        Item.useTime = 24;
        Item.UseSound = SoundID.Item8;
        Item.rare = ItemRarityID.Blue;
        Item.value = Item.sellPrice(silver: 20);
        Item.noMelee = true;
        Item.autoReuse = false;
        Item.maxStack = 1;
    }

    public override void UseStyle(Player player, Rectangle heldItemFrame)
    {
        // Match the arc of a diagonal summon staff while keeping the horizontal sprite in inventory.
        float facing = player.direction;
        float gravity = player.gravDir;
        player.itemRotation -= MathHelper.PiOver4 * facing * gravity;

        // Vanilla draws a swing from the bottom corner. Grip the shaft near the handle instead.
        Vector2 gripFromOrigin = new Vector2(heldItemFrame.Width * 0.14f * facing,
            -heldItemFrame.Height * 0.5f * gravity);
        player.itemLocation -= (gripFromOrigin * player.GetAdjustedItemScale(Item)).RotatedBy(player.itemRotation);
    }

    public override bool AltFunctionUse(Player player) => true;


    private bool HasLegacyData => profileId >= 0 || staffIdentity.Length > 0 ||
        boundOwnerName.Length > 0 || profileSnapshot is not null;

    private bool IsForeignTo(Player owner) => HasLegacyData &&
        (boundOwnerIdentity.Length > 0
            ? !string.Equals(boundOwnerIdentity, owner.GetModPlayer<CompanionPlayer>().PhantomOwnerIdentity, StringComparison.Ordinal)
            : boundOwnerName.Length > 0 && !string.Equals(boundOwnerName, owner.name, StringComparison.Ordinal));

    internal bool RecoverLegacy(Player owner, bool transfer = false)
    {
        if (!HasLegacyData || (IsForeignTo(owner) && !transfer))
            return false;

        CompanionPlayer data = owner.GetModPlayer<CompanionPlayer>();
        try
        {
            CompanionProfile existing = data.GetProfileByPhantomStaff(staffIdentity);
            if (existing is null && !IsForeignTo(owner) && staffIdentity.Length == 0 && profileId >= 0)
                existing = data.GetProfile(profileId);
            if (!data.IsOrdinaryProfile(existing))
            {
                if (profileSnapshot is null)
                {
                    if (profileId >= 0 || transfer)
                        return false;
                }
                else
                {
                    string identity = staffIdentity;
                    if (string.IsNullOrWhiteSpace(identity))
                    {
                        identity = profileSnapshot.GetString(nameof(CompanionProfile.PhantomStaffIdentity));
                        if (string.IsNullOrWhiteSpace(identity))
                            identity = $"legacy-staff:{boundOwnerIdentity}:{boundOwnerName}:{profileId}:{staffNumber}";
                    }
                    if (!data.RestorePhantomStaffSnapshot(profileSnapshot, identity))
                        return false;
                }
            }

            profileId = -1;
            staffIdentity = boundOwnerIdentity = boundOwnerName = string.Empty;
            staffNumber = 0;
            profileSnapshot = null;
            InvalidateNetworkSnapshotCache();
            return true;
        }
        catch (Exception exception)
        {
            WarnSnapshotOnce($"Could not migrate a Phantom Staff snapshot: {exception}");
            return false;
        }
    }

    internal static void RecoverStoredStaves(Player owner)
    {
        Item[][] inventories = [owner.inventory, owner.bank.item, owner.bank2.item, owner.bank3.item, owner.bank4.item];
        Item kept = null;
        foreach (Item[] storage in inventories)
        {
            kept = Array.Find(storage, item => item?.ModItem is PhantomStaff { HasLegacyData: false });
            if (kept is not null)
                break;
        }
        foreach (Item[] storage in inventories)
        {
            foreach (Item item in storage)
            {
                if (item?.ModItem is not PhantomStaff staff)
                    continue;
                if (staff.HasLegacyData)
                {
                    if (!staff.RecoverLegacy(owner))
                        continue;
                    if (kept is not null)
                    {
                        item.TurnToAir();
                        continue;
                    }
                }
                kept ??= item;
            }
        }
    }

    public override void UpdateInventory(Player player)
    {
        if (!CompanionRuntimePolicy.CanRunSyntheticPlayers || player.whoAmI != Main.myPlayer ||
            !HasLegacyData || Main.GameUpdateCount < nextLegacyCheck || IsForeignTo(player))
            return;
        nextLegacyCheck = Main.GameUpdateCount + 60;
        RecoverStoredStaves(player);
    }

    public override bool CanRightClick() => CompanionRuntimePolicy.CanRunSyntheticPlayers &&
        IsForeignTo(Main.LocalPlayer) && profileSnapshot is not null;

    public override bool ConsumeItem(Player player) => false;

    public override void RightClick(Player player)
    {
        if (player.whoAmI == Main.myPlayer && RecoverLegacy(player, transfer: true))
            Message("Roster.Imported", new Color(126, 230, 180));
    }

    public override bool CanUseItem(Player player) => !PhantomCommandWheel.Active &&
        !CompanionManagerPanel.IsOpen;

    public override bool? UseItem(Player player)
    {
        if (player.whoAmI != Main.myPlayer)
            return true;
        if (!CompanionRuntimePolicy.CanRunSyntheticPlayers)
        {
            Message("SingleplayerOnly", new Color(255, 160, 120));
            return true;
        }

        if (player.altFunctionUse == 2)
            CompanionManagerPanel.Open();
        else
            CompanionSquad.SummonNext(player, FindNearbySpawn(player, Main.MouseWorld));
        return true;
    }

    public override void ModifyTooltips(List<TooltipLine> tooltips)
    {
        AddLine("Swing", new Color(122, 229, 213));
        AddLine("Roster", new Color(145, 203, 255));
        AddLine("Wheel", new Color(245, 218, 135), MoreAIPlayer.CompanionWheelKeyDisplayName());

        if (Main.keyState.IsKeyDown(Keys.LeftShift) || Main.keyState.IsKeyDown(Keys.RightShift))
        {
            AddLine("Orders", new Color(181, 226, 173));
            AddLine("Beacon", new Color(243, 185, 128));
            AddLine("Build", new Color(201, 178, 248));
            AddLine("Rescue", new Color(252, 172, 170), MoreAIPlayer.CompanionRescueKeyDisplayName());
            if (IsForeignTo(Main.LocalPlayer) && profileSnapshot is not null)
                AddLine("Import", new Color(250, 191, 119));
        }
        else
            AddLine("Details", new Color(176, 181, 201));

        void AddLine(string key, Color color, params object[] args)
        {
            string text = Language.GetTextValue($"Mods.MoreAIPlayer.Items.PhantomStaff.{key}", args);
            tooltips.Add(new TooltipLine(Mod, key, text) { OverrideColor = color });
        }
    }

    public override bool PreDrawInInventory(SpriteBatch spriteBatch, Vector2 position, Rectangle frame,
        Color drawColor, Color itemColor, Vector2 origin, float scale)
    {
        Texture2D texture = TextureAssets.Item[Type].Value;
        if (Main.LocalPlayer is { active: true } owner && CompanionEntitySystem.CountActiveOwnedBy(owner.whoAmI) > 0)
        {
            Color glow = new Color(75, 245, 235, 210);
            for (int i = 0; i < 8; i++)
            {
                float angle = MathHelper.TwoPi * i / 8f;
                spriteBatch.Draw(texture, position + angle.ToRotationVector2() * 2.2f * scale,
                    frame, glow, 0f, origin, scale, SpriteEffects.None, 0f);
            }
        }
        spriteBatch.Draw(texture, position, frame, drawColor, 0f, origin, scale, SpriteEffects.None, 0f);
        return false;
    }

    public override void SaveData(TagCompound tag)
    {
        // SaveData is also called while the character-select preview is being built. At that
        // point Main.LocalPlayer can be in the middle of unloading its ModPlayer instances, so
        // this callback must only serialize the snapshot already maintained during gameplay.
        if (profileId >= 0)
            tag[nameof(profileId)] = profileId;
        if (!string.IsNullOrWhiteSpace(staffIdentity))
            tag[nameof(staffIdentity)] = staffIdentity;
        if (!string.IsNullOrWhiteSpace(boundOwnerIdentity))
            tag[nameof(boundOwnerIdentity)] = boundOwnerIdentity;
        if (!string.IsNullOrWhiteSpace(boundOwnerName))
            tag[nameof(boundOwnerName)] = boundOwnerName;
        if (staffNumber > 0)
            tag[nameof(staffNumber)] = staffNumber;
        if (profileSnapshot is not null)
            tag[nameof(profileSnapshot)] = profileSnapshot;
    }

    public override void LoadData(TagCompound tag)
    {
        profileId = tag.ContainsKey(nameof(profileId)) ? tag.GetInt(nameof(profileId)) : -1;
        staffIdentity = tag.ContainsKey(nameof(staffIdentity)) ? tag.GetString(nameof(staffIdentity)) : string.Empty;
        boundOwnerIdentity = tag.ContainsKey(nameof(boundOwnerIdentity)) ? tag.GetString(nameof(boundOwnerIdentity)) : string.Empty;
        boundOwnerName = tag.ContainsKey(nameof(boundOwnerName)) ? tag.GetString(nameof(boundOwnerName)) : string.Empty;
        staffNumber = Math.Max(0, tag.ContainsKey(nameof(staffNumber)) ? tag.GetInt(nameof(staffNumber)) : 0);
        profileSnapshot = tag.ContainsKey(nameof(profileSnapshot)) ? tag.GetCompound(nameof(profileSnapshot)) : null;
        InvalidateNetworkSnapshotCache();
    }

    public override void NetSend(BinaryWriter writer)
    {
        // NetSend is invoked on both clients and servers. It must serialize only item-owned state:
        // Main.LocalPlayer is not a valid owner context on a server and can belong to someone else.
        writer.Write(profileId);
        writer.Write(staffIdentity ?? string.Empty);
        writer.Write(boundOwnerIdentity ?? string.Empty);
        writer.Write(boundOwnerName ?? string.Empty);
        writer.Write(staffNumber);
        WriteSnapshot(writer, profileSnapshot);
    }

    public override void NetReceive(BinaryReader reader)
    {
        profileId = reader.ReadInt32();
        staffIdentity = reader.ReadString();
        boundOwnerIdentity = reader.ReadString();
        boundOwnerName = reader.ReadString();
        staffNumber = Math.Max(0, reader.ReadInt32());
        profileSnapshot = ReadSnapshot(reader);
    }

    private void WriteSnapshot(BinaryWriter writer, TagCompound snapshot)
    {
        if (snapshot is null)
        {
            writer.Write(0);
            return;
        }

        byte[] bytes = GetOrCreateNetworkSnapshot(snapshot);
        if (bytes is null)
        {
            // A negative length means "snapshot deliberately omitted". The receiver fails closed:
            // the staff metadata still syncs, but profile import is refused instead of disconnecting
            // the player with an oversized Terraria packet.
            writer.Write(-1);
            return;
        }

        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private TagCompound ReadSnapshot(BinaryReader reader)
    {
        int length = reader.ReadInt32();
        if (length <= 0)
        {
            cachedNetworkSnapshot = null;
            return null;
        }
        if (length > MaximumNetworkSnapshotBytes)
        {
            SkipBytes(reader, length);
            WarnSnapshotOnce($"Rejected a Phantom Staff network snapshot of {length} bytes; the safe limit is {MaximumNetworkSnapshotBytes} bytes.");
            cachedNetworkSnapshot = null;
            return null;
        }

        byte[] bytes = reader.ReadBytes(length);
        if (bytes.Length != length)
            throw new EndOfStreamException("Phantom Staff profile snapshot ended early.");

        try
        {
            using MemoryStream compressed = new(bytes, writable: false);
            using GZipStream gzip = new(compressed, CompressionMode.Decompress, leaveOpen: false);
            using MemoryStream uncompressed = new();
            CopyWithLimit(gzip, uncompressed, MaximumDecompressedSnapshotBytes);
            uncompressed.Position = 0;
            TagCompound snapshot = TagIO.FromStream(uncompressed, compressed: false);
            cachedNetworkSnapshot = bytes;
            snapshotWarningLogged = false;
            return snapshot;
        }
        catch (Exception exception)
        {
            cachedNetworkSnapshot = null;
            WarnSnapshotOnce($"Rejected an invalid Phantom Staff network snapshot: {exception.GetType().Name}: {exception.Message}");
            return null;
        }
    }

    private byte[] GetOrCreateNetworkSnapshot(TagCompound snapshot)
    {
        if (cachedNetworkSnapshot is not null)
            return cachedNetworkSnapshot;

        try
        {
            using MemoryStream uncompressed = new();
            TagIO.ToStream(snapshot, uncompressed, compress: false);
            if (uncompressed.Length > MaximumDecompressedSnapshotBytes)
            {
                WarnSnapshotOnce($"Phantom Staff profile snapshot is {uncompressed.Length} bytes before compression; the safe limit is {MaximumDecompressedSnapshotBytes} bytes.");
                return null;
            }

            uncompressed.Position = 0;
            using MemoryStream compressed = new();
            using (GZipStream gzip = new(compressed, CompressionLevel.Optimal, leaveOpen: true))
                uncompressed.CopyTo(gzip);

            if (compressed.Length > MaximumNetworkSnapshotBytes)
            {
                WarnSnapshotOnce($"Phantom Staff profile snapshot is {compressed.Length} compressed bytes; the safe network limit is {MaximumNetworkSnapshotBytes} bytes.");
                return null;
            }

            cachedNetworkSnapshot = compressed.ToArray();
            snapshotWarningLogged = false;
            return cachedNetworkSnapshot;
        }
        catch (Exception exception)
        {
            WarnSnapshotOnce($"Could not serialize the Phantom Staff network snapshot: {exception.GetType().Name}: {exception.Message}");
            return null;
        }
    }

    private void InvalidateNetworkSnapshotCache()
    {
        cachedNetworkSnapshot = null;
        snapshotWarningLogged = false;
    }

    private void WarnSnapshotOnce(string message)
    {
        if (snapshotWarningLogged)
            return;
        snapshotWarningLogged = true;
        Mod.Logger.Warn(message);
    }

    private static void CopyWithLimit(Stream source, Stream destination, int maximumBytes)
    {
        byte[] buffer = new byte[8192];
        int total = 0;
        while (true)
        {
            int read = source.Read(buffer, 0, buffer.Length);
            if (read <= 0)
                return;
            total = checked(total + read);
            if (total > maximumBytes)
                throw new InvalidDataException($"Decompressed snapshot exceeds {maximumBytes} bytes.");
            destination.Write(buffer, 0, read);
        }
    }

    private static void SkipBytes(BinaryReader reader, int length)
    {
        if (length < 0)
            throw new InvalidDataException("Negative snapshot length.");

        Stream stream = reader.BaseStream;
        if (stream.CanSeek)
        {
            long remaining = stream.Length - stream.Position;
            if (length > remaining)
                throw new EndOfStreamException("Phantom Staff profile snapshot ended early.");
            stream.Position += length;
            return;
        }

        byte[] buffer = new byte[8192];
        int remainingBytes = length;
        while (remainingBytes > 0)
        {
            int read = reader.Read(buffer, 0, Math.Min(buffer.Length, remainingBytes));
            if (read <= 0)
                throw new EndOfStreamException("Phantom Staff profile snapshot ended early.");
            remainingBytes -= read;
        }
    }

    private static Vector2 FindNearbySpawn(Player owner, Vector2 requested)
    {
        Vector2 offset = requested - owner.Center;
        if (offset.LengthSquared() > MaximumSummonDistance * MaximumSummonDistance)
            offset = Vector2.Normalize(offset) * MaximumSummonDistance;
        Vector2 desiredCenter = owner.Center + offset;
        Vector2 topLeft = desiredCenter - new Vector2(Player.defaultWidth, Player.defaultHeight) * 0.5f;
        if (!Collision.SolidCollision(topLeft, Player.defaultWidth, Player.defaultHeight))
            return desiredCenter;

        for (int ring = 1; ring <= 10; ring++)
        {
            for (int step = 0; step < 12; step++)
            {
                Vector2 candidate = owner.Center + (MathHelper.TwoPi * step / 12f).ToRotationVector2() * ring * 16f;
                topLeft = candidate - new Vector2(Player.defaultWidth, Player.defaultHeight) * 0.5f;
                if (!Collision.SolidCollision(topLeft, Player.defaultWidth, Player.defaultHeight))
                    return candidate;
            }
        }
        return owner.Center;
    }

    private static void Message(string key, Color color, params object[] args) => Main.NewText(T(key, args), color);
    private static string T(string key, params object[] args) =>
        Language.GetTextValue($"Mods.MoreAIPlayer.CompanionCommand.{key}", args);

    public override void AddRecipes()
    {
        CreateRecipe()
            .AddIngredient(ItemID.Wood, 20)
            .AddIngredient(ItemID.Amethyst, 3)
            .AddIngredient(ItemID.Topaz, 3)
            .AddTile(TileID.WorkBenches)
            .Register();
    }
}
