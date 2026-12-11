using Microsoft.VisualStudio.TestTools.UnitTesting;
using MonoTorrent;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace Wexflow.NetCore.Tests
{
    [TestClass]
    public class Torrent
    {
        private static readonly string BaseFolder = @"C:\WexflowTesting\Torrent";
        private static readonly string TorrentFile = Path.Combine(BaseFolder, "sample.torrent");
        private static readonly string BackupTorrentFile = Path.Combine(BaseFolder, "sample.torrent.bak");
        private static readonly string DownloadedFile = Path.Combine(BaseFolder, "sample.txt");

        private HttpListener _webSeedListener;
        private CancellationTokenSource _cts;

        [TestInitialize]
        public async System.Threading.Tasks.Task TestInitialize()
        {
            Directory.CreateDirectory(BaseFolder);

            // Backup original sample.torrent if not already backed up from an interrupted run
            if (!File.Exists(BackupTorrentFile) && File.Exists(TorrentFile))
            {
                File.Copy(TorrentFile, BackupTorrentFile, true);
            }

            if (File.Exists(DownloadedFile))
            {
                File.Delete(DownloadedFile);
            }

            var payload = Encoding.UTF8.GetBytes("Wexflow torrent integration test payload.");
            var seedSourceDir = Path.Combine(BaseFolder, "seed");
            Directory.CreateDirectory(seedSourceDir);
            var sourceFile = Path.Combine(seedSourceDir, "sample.txt");
            File.WriteAllBytes(sourceFile, payload);

            // Start a local HTTP web seed on a loopback port
            const int port = 18945;
            _cts = new CancellationTokenSource();
            _webSeedListener = new HttpListener();
            _webSeedListener.Prefixes.Add($"http://127.0.0.1:{port}/");
            _webSeedListener.Start();

            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                while (!_cts.IsCancellationRequested)
                {
                    try
                    {
                        var ctx = await _webSeedListener.GetContextAsync();
                        ctx.Response.ContentLength64 = payload.Length;
                        ctx.Response.OutputStream.Write(payload, 0, payload.Length);
                        ctx.Response.Close();
                    }
                    catch
                    {
                        break;
                    }
                }
            }, _cts.Token);

            var creator = new TorrentCreator { Private = true };
            creator.GetrightHttpSeeds.Add($"http://127.0.0.1:{port}/sample.txt");
            await creator.CreateAsync(new TorrentFileSource(sourceFile), TorrentFile);

            Directory.Delete(seedSourceDir, true);
        }

        [TestCleanup]
        public void TestCleanup()
        {
            _cts?.Cancel();
            _webSeedListener?.Close();

            if (File.Exists(DownloadedFile))
            {
                File.Delete(DownloadedFile);
            }

            // Restore original sample.torrent
            if (File.Exists(BackupTorrentFile))
            {
                File.Copy(BackupTorrentFile, TorrentFile, true);
                File.Delete(BackupTorrentFile);
            }
            else if (File.Exists(TorrentFile))
            {
                File.Delete(TorrentFile);
            }
        }

        [TestMethod]
        public async System.Threading.Tasks.Task TorrentTest()
        {
            Assert.IsFalse(File.Exists(DownloadedFile));
            _ = await Helper.StartWorkflow(163);
            Assert.IsTrue(File.Exists(DownloadedFile));
            Assert.AreEqual("Wexflow torrent integration test payload.", File.ReadAllText(DownloadedFile));
        }
    }
}