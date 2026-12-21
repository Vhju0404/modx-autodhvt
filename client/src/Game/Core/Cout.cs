using System;
public class Cout
{
	public static int count;

	[System.Diagnostics.Conditional("DEBUG")]
	public static void println(string s)
	{
	}

	[System.Diagnostics.Conditional("DEBUG")]
	public static void Log(string str)
	{
	}

	[System.Diagnostics.Conditional("DEBUG")]
	public static void LogError(string str)
	{
	}

	[System.Diagnostics.Conditional("DEBUG")]
	public static void LogError2(string str)
	{
	}

	[System.Diagnostics.Conditional("DEBUG")]
	public static void LogError3(string str)
	{
	}

	[System.Diagnostics.Conditional("DEBUG")]
	public static void LogWarning(string str)
	{
	}
}
