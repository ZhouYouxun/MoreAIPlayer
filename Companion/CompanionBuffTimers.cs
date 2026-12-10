using Terraria;
using Terraria.ID;

namespace MoreAIPlayer.Companion;

/// <summary>Vanilla only advances timed buffs on Main.myPlayer; companions update as remote
/// players. Mirror that missing timer step without running equipment/buff effects twice.</summary>
internal sealed class CompanionBuffTimers
{
    private readonly int[] observedTypes = new int[Player.MaxBuffs];
    private readonly int[] observedTimes = new int[Player.MaxBuffs];
    private readonly int[] nextTypes = new int[Player.MaxBuffs];
    private readonly int[] nextTimes = new int[Player.MaxBuffs];
    private ulong lastFrame = ulong.MaxValue;

    internal void Update(Player player)
    {
        if (!CompanionRuntimePolicy.CanRunSyntheticPlayers || player.whoAmI == Main.myPlayer ||
            lastFrame == Main.GameUpdateCount)
            return;
        lastFrame = Main.GameUpdateCount;
        System.Array.Clear(nextTypes);
        System.Array.Clear(nextTimes);

        for (int i = 0; i < Player.MaxBuffs; i++)
        {
            int type = player.buffType[i];
            int time = player.buffTime[i];
            if (type <= 0 || time <= 0 || type >= BuffID.Sets.TimeLeftDoesNotDecrease.Length)
                continue;
            int previousTime = 0;
            for (int j = 0; j < Player.MaxBuffs; j++)
                if (observedTypes[j] == type)
                {
                    previousTime = observedTimes[j];
                    break;
                }

            // AddBuff also reserves expert duration scaling for the local player.
            if ((previousTime <= 0 || time > previousTime + 1) && Main.expertMode &&
                BuffID.Sets.LongerExpertDebuff[type])
            {
                float multiplier = Main.GameModeInfo.IsJourneyMode
                    ? Main.RegisteredGameModes[Main.masterMode ? 2 : 1].DebuffTimeMultiplier
                    : Main.GameModeInfo.DebuffTimeMultiplier;
                time = System.Math.Max(time, (int)(time * multiplier));
            }
            if (!BuffID.Sets.TimeLeftDoesNotDecrease[type])
                time--;
            player.buffTime[i] = System.Math.Max(0, time);
            nextTypes[i] = type;
            nextTimes[i] = player.buffTime[i];
        }
        System.Array.Copy(nextTypes, observedTypes, Player.MaxBuffs);
        System.Array.Copy(nextTimes, observedTimes, Player.MaxBuffs);
    }

    internal void RemoveExpired(Player player)
    {
        for (int i = Player.MaxBuffs - 1; i >= 0; i--)
            if (player.buffType[i] > 0 && player.buffTime[i] <= 0)
                player.DelBuff(i);
    }
}
