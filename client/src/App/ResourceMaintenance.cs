using System;

internal sealed class ResourceMaintenance
{
    private long nextSweep;
    private long nextGentleGc;

    internal void Tick(long now)
    {
        if (now < nextSweep) return;
        nextSweep = now + 1000;

        bool isStanding = false;
        Char my = Char.myCharz();
        if (my != null && (my.statusMe == 1 || my.statusMe == 6))
        {
            isStanding = true;
        }

        long idleThreshold = isStanding ? 3000 : 15000;

        SmallImage.TrimUnused(now, idleThreshold);
        ImgByName.TrimUnused(now, idleThreshold);
        Effect.TrimUnused();
        bool hasMabu = false;
        for (int i = 0; i < GameScr.vCharInMap.size(); i++)
            if (GameScr.vCharInMap.elementAt(i) is Assets.src.g.Mabu) { hasMabu = true; break; }
        if (!hasMabu) Assets.src.g.Mabu.ReleaseSharedVisuals();
        Mob.TrimUnusedData(now);
        Image.TrimUnusedMetadata();
        WaveAudioEngine.Current?.TrimUnused(now);

        if (isStanding && now >= nextGentleGc)
        {
            nextGentleGc = now + 4000;
            Image.EvictUnusedRegionsImmediately();
            HiddenMemoryCleanup.CompactAndTrimWorkingSet();
        }
    }

    internal static void DoMapOrZoneCleanup(long now, bool mapChanged)
    {
        SmallImage.CleanUnusedIcons();
        ImgByName.PurgeUnused();
        Effect.TrimUnused();
        Image.EvictUnusedRegionsImmediately();
        Image.TrimUnusedMetadata();
        HiddenMemoryCleanup.CompactAndTrimWorkingSet();
    }
}

