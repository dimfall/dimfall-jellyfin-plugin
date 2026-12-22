namespace Jellyfin.Plugin.Dimfall.Core;

// The Jellyfin API keys, as far as pairing needs them.
public interface IApiKeys
{
    Task<string> CreateAsync();

    Task DeleteAsync(string key);
}

public sealed record Outcome(bool Ok, string Message);

public sealed class Pairing(Store store, DimfallClient client, Sync sync, PluginInfo info)
{
    private readonly SemaphoreSlim _lock = new(1, 1);

    public async Task<Outcome> ConnectAsync(
        string? address,
        string? code,
        ServerInfo server,
        IApiKeys apiKeys,
        CancellationToken token)
    {
        if (store.Unusable)
        {
            // The key would be lost at the next restart, and the code with it.
            return new Outcome(false, Messages.NoFolder(store.Folder));
        }

        if (Address.Normalize(address) is not { } url)
        {
            return new Outcome(false, Messages.BadAddress);
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            return new Outcome(false, Messages.NoCode);
        }

        if (Address.Normalize(server.Url) is null)
        {
            return new Outcome(false, Messages.BadServerAddress);
        }

        await _lock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var apiKey = await apiKeys.CreateAsync().ConfigureAwait(false);
            var keep = false;
            try
            {
                var request = new PairRequest(code.Trim(), server, apiKey, info.Version);
                var answer = await client.PairAsync(url, request, token).ConfigureAwait(false);
                if (answer.Body is not { Key.Length: > 0 } paired)
                {
                    return new Outcome(false, Messages.Pairing(answer.Status, answer.Code, answer.RetryAfter));
                }

                var earlier = store.State.Url ?? store.State.LastUrl;
                // Events made for one Dimfall are not for another.
                if (store.State.Url != url)
                {
                    store.Clear();
                    store.Update(_ => new State());
                }

                store.Update(s => s with
                {
                    Url = url,
                    Key = paired.Key,
                    Name = paired.Name,
                    Revoked = false,
                    TooOld = false,
                    Problem = null,
                });
                keep = paired.KeepApiKey;
                sync.Reset();
                return new Outcome(true, Messages.Connected(earlier == url ? null : earlier));
            }
            finally
            {
                if (!keep)
                {
                    await apiKeys.DeleteAsync(apiKey).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<Outcome> DisconnectAsync(CancellationToken token)
    {
        await _lock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var state = store.State;
            var told = true;
            if (state is { Url: { } url, Key: { } key, Revoked: false })
            {
                var answer = await client.UnpairAsync(url, key, token).ConfigureAwait(false);
                told = answer.Ok || answer.Status == 401;
            }

            store.Update(s => new State { LastUrl = s.Url ?? s.LastUrl });
            store.Clear();
            return new Outcome(true, told ? Messages.Disconnected : Messages.DisconnectedUntold);
        }
        finally
        {
            _lock.Release();
        }
    }
}
