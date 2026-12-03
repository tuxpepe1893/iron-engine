using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json;

namespace GodotTools.Export
{
    internal static class ExportOptimization
    {
        public static string[] PublishProperties(int runtime, bool optimize, int gcMode = 0, int readyToRun = 0)
        {
            var properties = new List<string>();
            if (runtime < 0 || runtime > 2) throw new ArgumentOutOfRangeException(nameof(runtime));
            if (gcMode < 0 || gcMode > 2) throw new ArgumentOutOfRangeException(nameof(gcMode));
            if (readyToRun < 0 || readyToRun > 2) throw new ArgumentOutOfRangeException(nameof(readyToRun));
            if (readyToRun != 0 && runtime != 1)
                throw new InvalidOperationException("ReadyToRun overrides require explicit Managed .NET runtime selection.");
            if (runtime == 1)
                properties.AddRange(new[] { "PublishAot=false", "PublishTrimmed=false", "EnableDynamicLoading=true" });
            if (runtime == 2)
                properties.AddRange(new[] { "PublishAot=true", "NativeLib=Shared", "PublishTrimmed=true",
                    "EnableDynamicLoading=false", "TrimmerSingleWarn=false" });
            if (optimize) properties.AddRange(new[] { "Optimize=true", "DebugSymbols=true", "DebugType=portable" });
            if (gcMode != 0) properties.Add("ServerGarbageCollection=" + (gcMode == 2 ? "true" : "false"));
            if (readyToRun != 0) properties.Add("PublishReadyToRun=" + (readyToRun == 2 ? "true" : "false"));
            return properties.ToArray();
        }

        public static void PreserveSymbols(string publishDirectory, string destination)
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (string file in Directory.EnumerateFiles(publishDirectory, "*", options))
            {
                string relative = Path.GetRelativePath(publishDirectory, file);
                if (!relative.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) &&
                    !relative.EndsWith(".dbg", StringComparison.OrdinalIgnoreCase) &&
                    !relative.EndsWith(".debug", StringComparison.OrdinalIgnoreCase) &&
                    !relative.Split(Path.DirectorySeparatorChar).Any(part => part.EndsWith(".dSYM", StringComparison.OrdinalIgnoreCase)))
                    continue;
                string target = Path.Combine(destination, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: false);
            }
        }

        public static void WriteReport(string output, int runtime, bool published, long memoryTarget, long storageTarget, string? symbolsDirectory = null, string[]? publishProperties = null)
        {
            var files = new List<(string Path, long Bytes)>();
            long? installedBytes = null;
            if (output.EndsWith(".app", StringComparison.OrdinalIgnoreCase) && Directory.Exists(output))
            {
                // Do not follow directory links outside the game bundle or count aliases twice.
                var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
                foreach (string file in Directory.EnumerateFiles(output, "*", options))
                    files.Add((Path.GetRelativePath(output, file), new FileInfo(file).Length));
                installedBytes = files.Sum(file => file.Bytes);
            }
            var report = new
            {
                schema_version = 1,
                runtime = new[] { "project", "managed", "nativeaot" }[runtime],
                publish_property_overrides = publishProperties ?? [],
                managed_publish_status = published ? "passed" : "failed",
                // The platform's final validation remains authoritative for export success.
                export_status = "unverified",
                external_symbols = new
                {
                    directory = symbolsDirectory,
                    files = symbolsDirectory != null && Directory.Exists(symbolsDirectory)
                        ? Directory.EnumerateFiles(symbolsDirectory, "*", SearchOption.AllDirectories).Select(file =>
                        {
                            using var stream = File.OpenRead(file);
                            return new
                            {
                                path = Path.GetRelativePath(symbolsDirectory, file),
                                bytes = stream.Length,
                                sha256 = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant()
                            };
                        }).ToArray() : [],
                },
                memory = new { actual_bytes = (long?)null, target_bytes = memoryTarget == 0 ? (long?)null : memoryTarget, status = "unverified" },
                storage = new
                {
                    actual_bytes = installedBytes,
                    target_bytes = storageTarget == 0 ? (long?)null : storageTarget,
                    status = installedBytes == null ? "unverified" : storageTarget == 0 ? "disabled" :
                        installedBytes > storageTarget ? "above_recommendation" : "within_recommendation"
                },
                largest_files = files.OrderByDescending(file => file.Bytes).Take(20).Select(file => new { path = file.Path, bytes = file.Bytes }),
            };
            File.WriteAllText(output + ".iron-export.json", JsonConvert.SerializeObject(report, Formatting.Indented) + "\n");
        }
    }
}
