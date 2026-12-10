using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace MoreAIPlayer.Companion.Content;

// ItemIO resolves these old names in inventories, chests, and nested item tags.
// It checks IsAir immediately after LoadData, before loading prefixes and globals.
[LegacyName("CompanionDebugger", "CompanionCommandBook", "CompanionBuilderBook")]
public sealed class RetiredCompanionBook : ModItem
{
    public override string Texture => $"Terraria/Images/Item_{ItemID.SpellTome}";
    public override void LoadData(TagCompound tag) => Item.TurnToAir();
    public override void UpdateInventory(Player player) => Item.TurnToAir();
    public override void Update(ref float gravity, ref float maxFallSpeed) => Item.TurnToAir();
}
