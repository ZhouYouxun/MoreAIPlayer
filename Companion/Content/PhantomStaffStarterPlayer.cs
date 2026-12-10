using System.Collections.Generic;
using Terraria;
using Terraria.DataStructures;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace MoreAIPlayer.Companion.Content;

/// <summary>New characters start with one staff; existing characters receive exactly one on the
/// first load after the feature is installed. The legacy migration also covers characters that already received a staff.</summary>
public sealed class PhantomStaffStarterPlayer : ModPlayer
{
    private bool rosterStaffGranted;

    public override IEnumerable<Item> AddStartingItems(bool mediumCoreDeath)
    {
        if (!mediumCoreDeath)
            yield return CreateStaff();
    }

    public override void OnEnterWorld()
    {
        if (Player.whoAmI != Main.myPlayer || !CompanionRuntimePolicy.CanRunSyntheticPlayers)
            return;
        PhantomStaff.RecoverStoredStaves(Player);
        if (rosterStaffGranted)
            return;
        if (!Player.HasItem(ModContent.ItemType<PhantomStaff>()))
            Player.QuickSpawnItem(new EntitySource_Misc("MoreAIPlayer:StarterPhantomStaff"), CreateStaff());
        rosterStaffGranted = true;
    }

    public override void SaveData(TagCompound tag) => tag[nameof(rosterStaffGranted)] = rosterStaffGranted;
    public override void LoadData(TagCompound tag) => rosterStaffGranted = tag.GetBool(nameof(rosterStaffGranted));

    private static Item CreateStaff()
    {
        Item item = new();
        item.SetDefaults(ModContent.ItemType<PhantomStaff>());
        return item;
    }
}
