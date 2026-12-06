using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using LiveSplit.Model;
using Xunit;

namespace LiveSplit.Portable.Tests;

public class OpenSplitsTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(directory, true);

    /// <summary>
    /// Answers one request on this machine with the given status and body.
    /// </summary>
    private static async Task<RunSession> Download(string status, byte[] body)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            Task server = Task.Run(async () =>
            {
                using TcpClient client = await listener.AcceptTcpClientAsync();
                NetworkStream stream = client.GetStream();
                await stream.ReadAsync(new byte[4096]);
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
                await stream.WriteAsync(body);
            });
            RunSession session = await RunSession.Download($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/run.lss");
            await server;
            return session;
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task DownloadedSplitsAreUnsavedAndBelongToNoFile()
    {
        string path = Path.Combine(directory, "source.lss");
        RunSession source = RunSession.CreateEmpty();
        source.Run.GameName = "Downloaded";
        source.Save(path);

        RunSession session = await Download("200 OK", File.ReadAllBytes(path));

        Assert.Equal("Downloaded", session.Run.GameName);
        Assert.True(session.Run.HasChanged);
        Assert.True(string.IsNullOrEmpty(session.Run.FilePath));
    }

    [Fact]
    public async Task FailuresAreReported()
    {
        await Assert.ThrowsAsync<System.Net.Http.HttpRequestException>(() => Download("404 Not Found", []));
        await Assert.ThrowsAnyAsync<Exception>(() => Download("200 OK", Encoding.UTF8.GetBytes("<html>no splits</html>")));
        await Assert.ThrowsAsync<ArgumentException>(() => RunSession.Download("file:///etc/hosts"));
        await Assert.ThrowsAsync<ArgumentException>(() => RunSession.Download("splits"));
    }

    [Fact]
    public void HistoryEntriesCanBeRemoved()
    {
        var recent = new RecentFiles(Path.Combine(directory, "recent.txt"));
        recent.Add(Path.Combine(directory, "a.lss"));
        recent.Add(Path.Combine(directory, "b.lss"));

        recent.Save([recent.Load()[1]]);

        Assert.Equal([Path.Combine(directory, "a.lss")], recent.Load());
    }
}
