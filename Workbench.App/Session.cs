using System;
using System.Net.Http;
using Workbench.Core;

namespace Workbench.App;

/// <summary>
/// The one live connection, shared by the tabs.
///
/// It exists so that saving settings in one tab immediately changes what the other two are
/// talking to, without either of them knowing where the token came from or having to be rebuilt.
/// <see cref="Changed"/> fires on connect and on disconnect; a tab that was showing rows from the
/// old organization clears them rather than leaving them to be mistaken for the new one's.
/// </summary>
public sealed class Session
{
    private HttpClient? http;

    public AzureDevOpsClient? Client { get; private set; }

    public Connection Connection { get; private set; } = new("", "");

    public bool IsConnected => Client is not null;

    public event EventHandler? Changed;

    /// <summary>
    /// Points the session at an organization. The previous HttpClient is disposed, because its
    /// Basic header carries the old token and a reused one would keep sending it.
    /// </summary>
    public void Connect(Connection connection, string token)
    {
        http?.Dispose();
        http = AzureDevOpsClient.CreateHttpClient(token);
        Connection = connection;
        Client = new AzureDevOpsClient(http, connection);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Disconnect()
    {
        http?.Dispose();
        http = null;
        Client = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Reconnects from what is already on disk, and says whether it could. Called once at
    /// startup, so that a configured machine opens straight onto the lists.
    /// </summary>
    public bool Restore()
    {
        var connection = SecretStore.LoadConnection();
        if (connection is null || !connection.IsConfigured || !SecretStore.HasToken) return false;

        Connect(connection, SecretStore.ReadToken());
        return true;
    }
}
