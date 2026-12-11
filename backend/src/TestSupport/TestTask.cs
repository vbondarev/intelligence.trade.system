namespace Intelligence.TradeSystem.TestSupport;

internal static class TestTask
{
    public static async Task<Task> WaitForAnyOrTimeoutAsync(TimeSpan timeout, params Task[] tasks)
    {
        using var cancellation = new CancellationTokenSource();
        var timer = Task.Delay(timeout, cancellation.Token);
        var contenders = tasks.Append(timer);
        var completed = await Task.WhenAny(contenders);
        await cancellation.CancelAsync();
        return completed;
    }
}
