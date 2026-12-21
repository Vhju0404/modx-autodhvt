public class MyAudioClip
{
	public string name;
	public object clip;
	public long timeStart;
	public MyAudioClip(string filename) { name = filename; }
	public void Play() { timeStart = mSystem.currentTimeMillis(); }
	public bool isPlaying() { return false; }
}
