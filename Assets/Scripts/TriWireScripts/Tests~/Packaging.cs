using System;
using System.IO;
using System.IO.Compression;
#if NET8_0_OR_GREATER
using System.Formats.Tar;
#endif
using System.Linq;
using System.Text;

internal static partial class Program
{
    private static void VerifyPackage(string path)
    {
#if NET8_0_OR_GREATER
        var paths = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        var assetPaths = new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal);
        var metadataIds = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        int metadata = 0;
        using (var file = File.OpenRead(path))
        using (var zip = new GZipStream(file, CompressionMode.Decompress))
        using (var archive = new TarReader(zip))
        {
            TarEntry entry;
            while ((entry = archive.GetNextEntry()) != null)
            {
                if (entry.Name.EndsWith("/pathname", StringComparison.Ordinal))
                {
                    using (var reader = new StreamReader(entry.DataStream, Encoding.UTF8, true, 1024, true))
                    {
                        string asset = reader.ReadToEnd().Trim();
                        Check(asset.StartsWith("Assets/TriWire/", StringComparison.Ordinal) || asset == "Assets/TriWire", "Unexpected packaged path: " + asset);
                        Check(paths.Add(asset), "Duplicate asset path: " + asset);
                        assetPaths[entry.Name.Split('/')[0]] = asset;
                    }
                }
                if (entry.Name.EndsWith("/asset.meta", StringComparison.Ordinal)) { metadata++; metadataIds.Add(entry.Name.Split('/')[0]); }
            }
        }
        foreach (string required in new[] { "Runtime/Components/UdpCommunication.cs", "Runtime/Components/TcpCommunication.cs", "Runtime/Components/WebSocketCommunication.cs", "Runtime/Components/HttpCommunication.cs", "Plugins/WebGL/TriWireWebSocket.jslib", "Plugins/Android/TriWire.androidlib", "Samples/TriWireDemo.unity", "Samples/Prefabs/TriWireDemo.prefab", "Editor/TriWireTools.cs", "README.md" })
            Check(paths.Contains("Assets/TriWire/" + required), "Package missing " + required);
        foreach (var asset in assetPaths)
            Check(metadataIds.Contains(asset.Key) || asset.Value.Contains(".androidlib/"), "Metadata missing for " + asset.Value);
        Check(!paths.Any(p => p.Contains("Tests~") || p.Contains("Distribution~")), "Development artifacts packaged");
        Console.WriteLine("PASS package contents: " + paths.Count + " assets, " + metadata + " metadata files");
#else
        throw new PlatformNotSupportedException("Package verification requires .NET 8.");
#endif
    }
}
