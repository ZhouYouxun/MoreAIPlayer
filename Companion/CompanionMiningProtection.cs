using Terraria;
using Terraria.ModLoader;

namespace MoreAIPlayer.Companion;

/// <summary>Final mutation guard, including explosions and mining animations already in flight.
/// The virtual execution scope identifies the automation owner only during its own item/projectile
/// work; real-player mining and natural world changes are not restricted.</summary>
internal static class CompanionMiningProtection
{
    internal static bool Blocked(int x, int y) => CompanionRuntimePolicy.CanMutateWorld &&
        Main.myPlayer >= 0 && Main.myPlayer < Main.maxPlayers &&
        CompanionEntitySystem.IsAutoCompanion(Main.player[Main.myPlayer]) &&
        CompanionMiningSafety.IsAutomationMiningBlocked(x, y);
}

public sealed class CompanionMiningProtectionGlobalTile : GlobalTile
{
    public override bool CanKillTile(int i, int j, int type, ref bool blockDamaged) =>
        !CompanionMiningProtection.Blocked(i, j);

    public override bool CanExplode(int i, int j, int type) => !CompanionMiningProtection.Blocked(i, j);
}

public sealed class CompanionMiningProtectionGlobalWall : GlobalWall
{
    public override void KillWall(int i, int j, int type, ref bool fail)
    {
        if (CompanionMiningProtection.Blocked(i, j))
            fail = true;
    }

    public override bool CanExplode(int i, int j, int type) => !CompanionMiningProtection.Blocked(i, j);
}
