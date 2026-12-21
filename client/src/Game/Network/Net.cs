using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

internal class Net
{
	private static readonly HttpClient client = new HttpClient(new SocketsHttpHandler
	{
		MaxConnectionsPerServer = 1,
		PooledConnectionIdleTimeout = TimeSpan.FromSeconds(2),
		PooledConnectionLifetime = TimeSpan.FromSeconds(30)
	})
	{
		DefaultRequestVersion = System.Net.HttpVersion.Version11,
		DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact
	};
	private static Task<string> request;
	private static Command callback;
	private static CancellationTokenSource cancellation;

	public static void update()
	{
		if (request == null || !request.IsCompleted) return;
		string result = string.Empty;
		if (request.Status == TaskStatus.RanToCompletion) result = request.Result;
		request = null;
		Command completed = callback; callback = null;
		cancellation?.Dispose(); cancellation = null;
		completed?.perform(result);
	}

	public static void connectHTTP(string link, Command callback)
	{
		Cancel();
		Net.callback = callback;
		cancellation = new CancellationTokenSource();
		request = Fetch(link, cancellation.Token);
	}

	private static async Task<string> Fetch(string link, CancellationToken token)
	{
		try { return await client.GetStringAsync(link, token).ConfigureAwait(false); }
		catch (HttpRequestException) { return string.Empty; }
		catch (OperationCanceledException) { return string.Empty; }
	}

	internal static void Cancel()
	{
		request = null; callback = null;
		cancellation?.Cancel(); cancellation?.Dispose(); cancellation = null;
	}

	public static void connectHTTP2(string link, Command callback)
	{
		if (link != null && callback != null) callback.perform(link);
	}
}
