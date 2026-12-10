using System;
using System.Collections.Generic;
using System.Reflection;
using Terraria;
using Terraria.ID;

namespace MoreAIPlayer.Companion;

/// <summary>Optional Thorium support. Only reads the installed mod's published item metadata;
/// casting, healing strength, cooldowns and on-heal effects remain Thorium's own item/projectile code.</summary>
internal static class CompanionHealingBridge
{
    private sealed record Fields(FieldInfo Kind, FieldInfo Amount);
    private static readonly Dictionary<Type, Fields> ItemFields = [];

    internal static void Clear() => ItemFields.Clear();

    internal static bool IsAllyHealingItem(Item item) => TryGetHealing(item, out _);

    internal static bool TryGetHealing(Item item, out int healing)
    {
        healing = 0;
        if (item is null || item.IsAir || item.ModItem is null || item.damage > 0 || item.useStyle == ItemUseStyleID.None)
            return false;
        Type type = item.ModItem.GetType();
        if (!ItemFields.TryGetValue(type, out Fields fields))
        {
            Type parent = type;
            while (parent is not null && parent.FullName != "ThoriumMod.Items.ThoriumItem")
                parent = parent.BaseType;
            fields = parent is null ? new(null, null) :
                new(parent.GetField("healType"), parent.GetField("healAmount"));
            ItemFields[type] = fields;
        }
        if (fields.Kind is null || fields.Amount is null)
            return false;
        try
        {
            string kind = fields.Kind.GetValue(item.ModItem)?.ToString();
            healing = Convert.ToInt32(fields.Amount.GetValue(item.ModItem));
            return healing > 0 && kind is "Ally" or "AllyAndPlayer";
        }
        catch
        {
            return false; // An incompatible optional-mod revision must not disable ordinary AI.
        }
    }

    internal static Player FindWoundedAlly(CompanionInstance healer, Player owner, int healing)
    {
        if (CompanionEntitySystem.IsOrdinaryHostileCompanion(healer.Entity))
            return null;
        Player best = null;
        float bestRatio = 0.92f;
        void Consider(Player target)
        {
            if (!target.active || target.dead || target == healer.Entity || target.statLifeMax2 <= 0 ||
                target.statLifeMax2 - target.statLife < Math.Max(2, healing) ||
                Microsoft.Xna.Framework.Vector2.DistanceSquared(healer.Entity.Center, target.Center) > 600f * 600f)
                return;
            float ratio = target.statLife / (float)target.statLifeMax2;
            if (ratio < bestRatio)
            {
                bestRatio = ratio;
                best = target;
            }
        }
        Consider(owner);
        foreach (CompanionInstance ally in CompanionEntitySystem.LiveInstances)
            if (ally.OwnerWhoAmI == healer.OwnerWhoAmI && !ally.IsAutoIdentity &&
                !CompanionEntitySystem.IsOrdinaryHostileCompanion(ally.Entity))
                Consider(ally.Entity);
        return best;
    }
}
