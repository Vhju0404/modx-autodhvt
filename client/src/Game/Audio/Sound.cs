public static class Sound
{
    public static bool isSound = true;
    public static bool isNotPlay;
    public static bool stopAll;
    public static int l1;

    public static void setActivity(SoundMn.AssetManager unused) { }

    public static void init(int[] musicIds, int[] soundIds)
    {
        l1 = musicIds.Length;
    }

    public static void playSound(int id, float volume)
    {
        if (!PresentationState.Active || isNotPlay || stopAll || !isSound || !GameCanvas.isPlaySound || !ModKit.EcoRender.AllowAudio) return;
        WaveAudioEngine.Current?.Play(id + l1, volume, loop: false, music: false);
    }

    public static void playMus(int id, float volume, bool loop)
    {
        if (!PresentationState.Active || isNotPlay || stopAll || !isSound || !GameCanvas.isPlaySound || !ModKit.EcoRender.AllowAudio) return;
        float unityVolume = volume - 0.3f;
        if (unityVolume <= 0f) unityVolume = 0.01f;
        if (id == SoundMn.AIR_SHIP) unityVolume += 0.2f;
        WaveAudioEngine.Current?.Play(id, unityVolume, loop, music: true);
    }

    public static bool isPlayingSound()
    {
        return WaveAudioEngine.Current?.IsPlaying(SoundMn.RAIN) == true;
    }

    public static void stopAllz() => WaveAudioEngine.Current?.StopAll();
}
