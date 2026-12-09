using Godot;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using GodotTools.Build;
using GodotTools.Internals;
using Directory = GodotTools.Utils.Directory;
using File = GodotTools.Utils.File;
using OS = GodotTools.Utils.OS;
using Path = System.IO.Path;
using System.Globalization;

namespace GodotTools.Export
{
    public partial class ExportPlugin : EditorExportPlugin
    {
        public override string _GetName() => "C#";

        private List<string> _tempFolders = new List<string>();
        private string? _optimizationExportPath;
        private string? _symbolsDirectory;
        private int _exportRuntime;
        private string[] _publishProperties = [];
        private bool _managedPublishComplete;
        private long _memoryTarget;
        private long _storageTarget;

        private static bool ProjectContainsDotNet()
        {
            return File.Exists(GodotSharpDirs.ProjectSlnPath);
        }

        public override string[] _GetExportFeatures(EditorExportPlatform platform, bool debug)
        {
            if (!ProjectContainsDotNet())
                return Array.Empty<string>();

            return new string[] { "dotnet" };
        }

        public override Godot.Collections.Array<Godot.Collections.Dictionary> _GetExportOptions(EditorExportPlatform platform)
        {
            var exportOptionList = new Godot.Collections.Array<Godot.Collections.Dictionary>();

            exportOptionList.Add(new Godot.Collections.Dictionary
            {
                { "option", new Godot.Collections.Dictionary {
                    { "name", "dotnet/runtime_mode" }, { "type", (int)Variant.Type.Int },
                    { "hint", (int)PropertyHint.Enum }, { "hint_string", "Project Settings,Managed .NET,NativeAOT" } } },
                { "default_value", 0 }
            });
            exportOptionList.Add(new Godot.Collections.Dictionary
            {
                { "option", new Godot.Collections.Dictionary {
                    { "name", "dotnet/optimization/enabled" }, { "type", (int)Variant.Type.Bool } } },
                { "default_value", false }
            });
            foreach (var option in new[] {
                (Name: "dotnet/gc_mode", Choices: "Project Settings,Workstation,Server"),
                (Name: "dotnet/ready_to_run", Choices: "Project Settings,Disabled,Enabled") })
                exportOptionList.Add(new Godot.Collections.Dictionary
                {
                    { "option", new Godot.Collections.Dictionary {
                        { "name", option.Name }, { "type", (int)Variant.Type.Int },
                        { "hint", (int)PropertyHint.Enum }, { "hint_string", option.Choices } } },
                    { "default_value", 0 }
                });
            foreach (string target in new[] { "memory_target_bytes", "storage_target_bytes" })
                exportOptionList.Add(new Godot.Collections.Dictionary
                {
                    { "option", new Godot.Collections.Dictionary {
                        { "name", "dotnet/optimization/" + target }, { "type", (int)Variant.Type.Int },
                        { "hint", (int)PropertyHint.Range }, { "hint_string", "0,1000000000000,1,or_greater" } } },
                    { "default_value", 1_000_000_000L }
                });

            exportOptionList.Add
            (
                new Godot.Collections.Dictionary()
                {
                    {
                        "option", new Godot.Collections.Dictionary()
                        {
                            { "name", "dotnet/include_scripts_content" },
                            { "type", (int)Variant.Type.Bool }
                        }
                    },
                    { "default_value", false }
                }
            );
            exportOptionList.Add
            (
                new Godot.Collections.Dictionary()
                {
                    {
                        "option", new Godot.Collections.Dictionary()
                        {
                            { "name", "dotnet/include_debug_symbols" },
                            { "type", (int)Variant.Type.Bool }
                        }
                    },
                    { "default_value", true }
                }
            );
            exportOptionList.Add
            (
                new Godot.Collections.Dictionary()
                {
                    {
                        "option", new Godot.Collections.Dictionary()
                        {
                            { "name", "dotnet/embed_build_outputs" },
                            { "type", (int)Variant.Type.Bool }
                        }
                    },
                    { "default_value", false }
                }
            );
            return exportOptionList;
        }

        private void AddExceptionMessage(EditorExportPlatform platform, Exception exception)
        {
            string? exceptionMessage = exception.Message;
            if (string.IsNullOrEmpty(exceptionMessage))
            {
                exceptionMessage = $"Exception thrown: {exception.GetType().Name}";
            }

            platform.AddMessage(EditorExportPlatform.ExportMessageType.Error, "Export .NET Project", exceptionMessage);

            // We also print exceptions as we receive them to stderr.
            Console.Error.WriteLine(exception);
        }

        // With this method we can override how a file is exported in the PCK
        public override void _ExportFile(string path, string type, string[] features)
        {
            base._ExportFile(path, type, features);

            if (type != Internal.CSharpLanguageType)
                return;

            if (Path.GetExtension(path) != Internal.CSharpLanguageExtension)
                throw new ArgumentException(
                    $"Resource of type {Internal.CSharpLanguageType} has an invalid file extension: {path}",
                    nameof(path));

            if (!ProjectContainsDotNet())
            {
                GetExportPlatform().AddMessage(EditorExportPlatform.ExportMessageType.Error, "Export .NET Project", $"This project contains C# files but no solution file was found at the following path: {GodotSharpDirs.ProjectSlnPath}\n" +
                    "A solution file is required for projects with C# files. Please ensure that the solution file exists in the specified location and try again.");
                throw new InvalidOperationException($"{path} is a C# file but no solution file exists.");
            }

            // TODO: What if the source file is not part of the game's C# project?

            bool includeScriptsContent = (bool)GetOption("dotnet/include_scripts_content");

            if (!includeScriptsContent)
            {
                // We don't want to include the source code on exported games.

                // Sadly, Godot prints errors when adding an empty file (nothing goes wrong, it's just noise).
                // Because of this, we add a file which contains a line break.
                AddFile(path, System.Text.Encoding.UTF8.GetBytes("\n"), remap: false);

                // Tell the Godot exporter that we already took care of the file.
                Skip();
            }
        }

        public override void _ExportBegin(string[] features, bool isDebug, string path, uint flags)
        {
            base._ExportBegin(features, isDebug, path, flags);

            try
            {
                _ExportBeginImpl(features, isDebug, path, flags);
            }
            catch (Exception e)
            {
                AddExceptionMessage(GetExportPlatform(), e);
            }
        }

        private void _ExportBeginImpl(string[] features, bool isDebug, string path, long flags)
        {
            _ = flags; // Unused.
            _optimizationExportPath = null;
            _symbolsDirectory = null;
            _managedPublishComplete = false;
            _publishProperties = [];

            if (!ProjectContainsDotNet())
                return;

            string osName = GetExportPlatform().GetOsName();

            if (!TryDeterminePlatformFromOSName(osName, out string? platform))
                throw new NotSupportedException("Target platform not supported.");

            if (!new[] { OS.Platforms.Windows, OS.Platforms.LinuxBSD, OS.Platforms.MacOS, OS.Platforms.Android, OS.Platforms.iOS }
                    .Contains(platform))
            {
                throw new NotImplementedException("Target platform not yet implemented.");
            }

            _exportRuntime = (int)GetOption("dotnet/runtime_mode");
            bool optimizationEnabled = (bool)GetOption("dotnet/optimization/enabled");
            bool optimizeRelease = optimizationEnabled && !isDebug;
            if (optimizeRelease)
                _symbolsDirectory = path + ".symbols/" + Guid.NewGuid().ToString("N");
            if (_exportRuntime != 0 && platform != OS.Platforms.MacOS && platform != OS.Platforms.Windows && platform != OS.Platforms.LinuxBSD)
                throw new NotSupportedException("Explicit .NET runtime selection currently supports desktop exports. Use Project Settings on other platforms.");
            _publishProperties = ExportOptimization.PublishProperties(_exportRuntime, optimizeRelease,
                (int)GetOption("dotnet/gc_mode"), (int)GetOption("dotnet/ready_to_run"));
            if (optimizationEnabled)
            {
                _optimizationExportPath = path;
                _memoryTarget = Math.Max(0, (long)GetOption("dotnet/optimization/memory_target_bytes"));
                _storageTarget = Math.Max(0, (long)GetOption("dotnet/optimization/storage_target_bytes"));
            }
            PublishConfig publishConfig = new()
            {
                BuildConfig = isDebug ? "ExportDebug" : "ExportRelease",
                IncludeDebugSymbols = !optimizeRelease && (bool)GetOption("dotnet/include_debug_symbols"),
                RidOS = OS.DotNetOSPlatformMap[platform],
                Archs = [],
                UseTempDir = platform != OS.Platforms.iOS, // xcode project links directly to files in the publish dir, so use one that sticks around.
                BundleOutputs = true,
            };

            if (platform == OS.Platforms.Android && (features.Contains("x86_32") || features.Contains("x86")))
            {
                // CoreCLR has no Android x86 runtime pack, restore of android-x86 fails with NU1101.
                throw new NotSupportedException(
                    "C# on Android supports arm64, arm32 and x86_64; CoreCLR has no x86 runtime. Disable the x86 architecture in the Android export preset.");
            }

            if (features.Contains("x86_64"))
            {
                publishConfig.Archs.Add("x86_64");
            }

            if (features.Contains("x86_32"))
            {
                publishConfig.Archs.Add("x86_32");
            }

            if (features.Contains("arm64"))
            {
                publishConfig.Archs.Add("arm64");
            }

            if (features.Contains("arm32"))
            {
                publishConfig.Archs.Add("arm32");
            }

            if (features.Contains("universal"))
            {
                if (platform == OS.Platforms.MacOS)
                {
                    publishConfig.Archs.Add("x86_64");
                    publishConfig.Archs.Add("arm64");
                }
            }

            var targets = new List<PublishConfig> { publishConfig };

            if (platform == OS.Platforms.iOS)
            {
                targets.Add(new PublishConfig
                {
                    BuildConfig = publishConfig.BuildConfig,
                    Archs = ["arm64", "x86_64"],
                    BundleOutputs = false,
                    IncludeDebugSymbols = publishConfig.IncludeDebugSymbols,
                    RidOS = OS.DotNetOS.iOSSimulator,
                    UseTempDir = false,
                });
            }

            List<string> outputPaths = new();

            bool embedBuildResults = ((bool)GetOption("dotnet/embed_build_outputs") || platform == OS.Platforms.Android) && platform != OS.Platforms.MacOS;

            var exportedJars = new HashSet<string>();

            foreach (PublishConfig config in targets)
            {
                string ridOS = config.RidOS;
                string buildConfig = config.BuildConfig;
                bool includeDebugSymbols = config.IncludeDebugSymbols;

                foreach (string arch in config.Archs)
                {
                    string ridArch = DetermineRuntimeIdentifierArch(arch, platform);
                    string runtimeIdentifier = $"{ridOS}-{ridArch}";
                    string projectDataDirName = $"data_{GodotSharpDirs.CSharpProjectName}_{platform}_{arch}";
                    if (platform == OS.Platforms.MacOS)
                    {
                        projectDataDirName = Path.Combine("Contents", "Resources", projectDataDirName);
                    }

                    // Create temporary publish output directory.
                    string publishOutputDir;

                    if (config.UseTempDir)
                    {
                        publishOutputDir = Path.Combine(Path.GetTempPath(), "godot-publish-dotnet",
                            $"{System.Environment.ProcessId}-{buildConfig}-{runtimeIdentifier}");
                        _tempFolders.Add(publishOutputDir);
                    }
                    else
                    {
                        publishOutputDir = Path.Combine(GodotSharpDirs.ProjectBaseOutputPath, "godot-publish-dotnet",
                            $"{buildConfig}-{runtimeIdentifier}");
                    }

                    outputPaths.Add(publishOutputDir);

                    if (!Directory.Exists(publishOutputDir))
                        Directory.CreateDirectory(publishOutputDir);

                    // Execute dotnet publish.
                    if (!BuildManager.PublishProjectBlocking(buildConfig, platform,
                            runtimeIdentifier, publishOutputDir, includeDebugSymbols || optimizeRelease, _publishProperties))
                    {
                        throw new InvalidOperationException("Failed to build project. Check MSBuild panel for details.");
                    }

                    if (_symbolsDirectory != null)
                        ExportOptimization.PreserveSymbols(publishOutputDir, Path.Combine(_symbolsDirectory, runtimeIdentifier));

                    string soExt = ridOS switch
                    {
                        OS.DotNetOS.Win or OS.DotNetOS.Win10 => "dll",
                        OS.DotNetOS.OSX or OS.DotNetOS.iOS or OS.DotNetOS.iOSSimulator => "dylib",
                        _ => "so"
                    };

                    string assemblyPath = Path.Combine(publishOutputDir, $"{GodotSharpDirs.ProjectAssemblyName}.dll");
                    string nativeAotPath = Path.Combine(publishOutputDir,
                        $"{GodotSharpDirs.ProjectAssemblyName}.{soExt}");

                    if (!File.Exists(assemblyPath) && !File.Exists(nativeAotPath))
                    {
                        throw new NotSupportedException(
                            $"Publish succeeded but project assembly not found at '{assemblyPath}' or '{nativeAotPath}'.");
                    }

                    // For ios simulator builds, skip packaging the build outputs.
                    if (!config.BundleOutputs)
                        continue;

                    var manifest = new StringBuilder();

                    // The 3D renderer (Borealis) loads from <assemblies folder>/Borealis, next to the project's assemblies.
                    if (platform is OS.Platforms.Windows or OS.Platforms.LinuxBSD or OS.Platforms.MacOS)
                        CopyBorealis(publishOutputDir);

                    // Add to the exported project shared object list or packed resources.
                    RecursePublishContents(publishOutputDir,
                        filterDir: dir =>
                        {
                            if (!includeDebugSymbols && dir.EndsWith(".dsym", StringComparison.OrdinalIgnoreCase))
                                return false;
                            if (platform == OS.Platforms.iOS)
                            {
                                // Exclude dsym folders.
                                return !dir.EndsWith(".dsym", StringComparison.OrdinalIgnoreCase);
                            }

                            return true;
                        },
                        filterFile: file =>
                        {
                            if (!includeDebugSymbols && (file.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) ||
                                file.EndsWith(".dbg", StringComparison.OrdinalIgnoreCase) ||
                                file.EndsWith(".debug", StringComparison.OrdinalIgnoreCase)))
                                return false;
                            if (platform == OS.Platforms.Android && buildConfig == "ExportRelease")
                            {
                                // The debugger and DAC support libraries are only useful in debug exports.
                                string name = Path.GetFileName(file);
                                if (name is "libmscordaccore.so" or "libmscordbi.so" or "mscordaccore.so" or "mscordbi.so")
                                    return false;
                            }

                            if (platform == OS.Platforms.iOS)
                            {
                                // Exclude the dylib artifact, since it's included separately as an xcframework.
                                return Path.GetFileName(file) != $"{GodotSharpDirs.ProjectAssemblyName}.dylib";
                            }

                            return true;
                        },
                        recurseDir: dir =>
                        {
                            if (platform == OS.Platforms.iOS)
                            {
                                // Don't recurse into dsym folders.
                                return !dir.EndsWith(".dsym", StringComparison.OrdinalIgnoreCase);
                            }

                            return true;
                        },
                        addEntry: (path, isFile) =>
                        {
                            // We get called back for both directories and files, but we only package files for now.
                            if (isFile)
                            {
                                if (embedBuildResults)
                                {
                                    if (platform == OS.Platforms.Android)
                                    {
                                        string fileName = Path.GetFileName(path);

                                        if (IsSharedObject(fileName))
                                        {
                                            if (fileName.EndsWith(".so") && !fileName.StartsWith("lib"))
                                            {
                                                // Add 'lib' prefix required for all native libraries in Android.
                                                string newPath = string.Concat(path.AsSpan(0, path.Length - fileName.Length), "lib", fileName);
                                                Godot.DirAccess.RenameAbsolute(path, newPath);
                                                path = newPath;
                                            }

                                            if (fileName.EndsWith(".a"))
                                            {
                                                // Don't export static libraries for Android.
                                                return;
                                            }

                                            AddSharedObject(path, tags: new string[] { arch },
                                                Path.Join(projectDataDirName,
                                                    Path.GetRelativePath(publishOutputDir,
                                                        Path.GetDirectoryName(path)!)));

                                            return;
                                        }

                                        bool IsSharedObject(string fileName)
                                        {
                                            if (fileName.EndsWith(".jar"))
                                            {
                                                // Don't export the same jar twice. Otherwise we will have conflicts.
                                                // This can happen when exporting for multiple architectures. Dotnet
                                                // stores the jars in .iron/mono/temp/bin/Export[Debug|Release] per
                                                // target architecture. Jars are cpu agnostic so only 1 is needed.
                                                var jarName = Path.GetFileName(fileName);
                                                return exportedJars.Add(jarName);
                                            }

                                            if (fileName.EndsWith(".so") || fileName.EndsWith(".a") || fileName.EndsWith(".dex"))
                                            {
                                                return true;
                                            }

                                            return false;
                                        }
                                    }

                                    string filePath = SanitizeSlashes(Path.GetRelativePath(publishOutputDir, path));
                                    byte[] fileData = File.ReadAllBytes(path);
                                    string hash = Convert.ToBase64String(SHA512.HashData(fileData));

                                    manifest.Append(CultureInfo.InvariantCulture, $"{filePath}\t{hash}\n");

                                    AddFile($"res://.iron/mono/publish/{arch}/{filePath}", fileData, false);
                                }
                                else
                                {
                                    if (platform == OS.Platforms.iOS && path.EndsWith(".dat", StringComparison.OrdinalIgnoreCase))
                                    {
                                        AddAppleEmbeddedPlatformBundleFile(path);
                                    }
                                    else
                                    {
                                        AddSharedObject(path, tags: null,
                                            Path.Join(projectDataDirName,
                                                Path.GetRelativePath(publishOutputDir,
                                                    Path.GetDirectoryName(path)!)));
                                    }
                                }
                            }
                        });

                    if (embedBuildResults)
                    {
                        byte[] fileData = Encoding.Default.GetBytes(manifest.ToString());
                        AddFile($"res://.iron/mono/publish/{arch}/.dotnet-publish-manifest", fileData, false);
                    }
                }
            }

            if (platform == OS.Platforms.iOS)
            {
                if (outputPaths.Count > 2)
                {
                    // lipo the simulator binaries together

                    string outputPath = Path.Combine(outputPaths[1], $"{GodotSharpDirs.ProjectAssemblyName}.dylib");
                    string[] files = outputPaths
                        .Skip(1)
                        .Select(path => Path.Combine(path, $"{GodotSharpDirs.ProjectAssemblyName}.dylib"))
                        .ToArray();

                    if (!Internal.LipOCreateFile(outputPath, files))
                    {
                        throw new InvalidOperationException($"Failed to 'lipo' simulator binaries.");
                    }

                    outputPaths.RemoveRange(2, outputPaths.Count - 2);
                }

                string xcFrameworkPath = Path.Combine(GodotSharpDirs.ProjectBaseOutputPath, publishConfig.BuildConfig, $"{GodotSharpDirs.ProjectAssemblyName}_aot.xcframework");
                if (!BuildManager.GenerateXCFrameworkBlocking(outputPaths, xcFrameworkPath))
                {
                    throw new InvalidOperationException("Failed to generate xcframework.");
                }

                AddAppleEmbeddedPlatformEmbeddedFramework(xcFrameworkPath);
            }
            _managedPublishComplete = true;
        }

        /// <summary>
        /// Copies the editor's 3D renderer (GodotSharp/Borealis: Iron.Borealis and the Borealis assemblies, the shaders under
        /// game/ and the Slang libraries under game/bin) into the publish output, so the export carries it. The native side
        /// finds it as &lt;assemblies folder&gt;/Borealis. Without it an exported game draws no 3D.
        /// </summary>
        private void CopyBorealis(string publishOutputDir)
        {
            string source = Path.Combine(Path.GetDirectoryName(GodotSharpDirs.DataEditorToolsDir)!, "Borealis");

            if (!System.IO.File.Exists(Path.Combine(source, "Iron.Borealis.dll")))
            {
                GetExportPlatform().AddMessage(EditorExportPlatform.ExportMessageType.Warning, "Export .NET Project",
                    $"The 3D renderer was not found at '{source}': the exported game will not draw 3D.");
                return;
            }

            string target = Path.Combine(publishOutputDir, "Borealis");

            foreach (string dir in System.IO.Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
                System.IO.Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, dir)));

            System.IO.Directory.CreateDirectory(target);

            foreach (string file in System.IO.Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                System.IO.File.Copy(file, Path.Combine(target, Path.GetRelativePath(source, file)), overwrite: true);
        }

        private static void RecursePublishContents(string path, Func<string, bool> filterDir,
            Func<string, bool> filterFile, Func<string, bool> recurseDir,
            Action<string, bool> addEntry)
        {
            foreach (string file in Directory.GetFiles(path, "*", SearchOption.TopDirectoryOnly))
            {
                if (filterFile(file))
                {
                    addEntry(file, true);
                }
            }

            foreach (string dir in Directory.GetDirectories(path, "*", SearchOption.TopDirectoryOnly))
            {
                if (filterDir(dir))
                {
                    addEntry(dir, false);
                    if (recurseDir(dir))
                    {
                        RecursePublishContents(dir, filterDir, filterFile, recurseDir, addEntry);
                    }
                }
            }
        }

        private string SanitizeSlashes(string path)
        {
            if (Path.DirectorySeparatorChar == '\\')
                return path.Replace('\\', '/');
            return path;
        }

        private static string DetermineRuntimeIdentifierArch(string arch, string platform)
        {
            if (platform == OS.Platforms.Android)
            {
                // CoreCLR runtime packs for Android exist for arm, arm64 and x64 only.
                return arch switch
                {
                    "x86_64" or "x64" => "x64",
                    "arm32" or "armeabi-v7a" => "arm",
                    "arm64" or "arm64-v8a" => "arm64",
                    _ => throw new NotSupportedException(
                        $"C# on Android supports arm64, arm32 and x86_64; CoreCLR has no x86 runtime (architecture '{arch}').")
                };
            }

            return arch switch
            {
                "x86" => "x86",
                "x86_32" => "x86",
                "x64" => "x64",
                "x86_64" => "x64",
                "armeabi-v7a" => "arm",
                "arm64-v8a" => "arm64",
                "arm32" => "arm",
                "arm64" => "arm64",
                _ => throw new ArgumentOutOfRangeException(nameof(arch), arch, "Unexpected architecture")
            };
        }

        public override void _ExportEnd()
        {
            base._ExportEnd();
            if (_optimizationExportPath != null)
            {
                try
                {
                    ExportOptimization.WriteReport(_optimizationExportPath, _exportRuntime, _managedPublishComplete, _memoryTarget, _storageTarget, _symbolsDirectory, _publishProperties);
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                {
                    GetExportPlatform().AddMessage(EditorExportPlatform.ExportMessageType.Warning,
                        "Export Optimization Report", error.Message);
                }
                _optimizationExportPath = null;
            }

            string aotTempDir = Path.Combine(Path.GetTempPath(), $"godot-aot-{System.Environment.ProcessId}");

            if (Directory.Exists(aotTempDir))
                Directory.Delete(aotTempDir, recursive: true);

            foreach (string folder in _tempFolders)
            {
                Directory.Delete(folder, recursive: true);
            }
            _tempFolders.Clear();
        }

        /// <summary>
        /// Tries to determine the platform from the export preset's platform OS name.
        /// </summary>
        /// <param name="osName">Name of the export operating system.</param>
        /// <param name="platform">Platform name for the recognized supported platform.</param>
        /// <returns>
        /// <see langword="true"/> when the platform OS name is recognized as a supported platform,
        /// <see langword="false"/> otherwise.
        /// </returns>
        private static bool TryDeterminePlatformFromOSName(string osName, [NotNullWhen(true)] out string? platform)
        {
            if (OS.PlatformFeatureMap.TryGetValue(osName, out platform))
            {
                return true;
            }

            platform = null;
            return false;
        }

        private struct PublishConfig
        {
            public bool UseTempDir;
            public bool BundleOutputs;
            public string RidOS;
            public HashSet<string> Archs;
            public string BuildConfig;
            public bool IncludeDebugSymbols;
        }
    }
}
