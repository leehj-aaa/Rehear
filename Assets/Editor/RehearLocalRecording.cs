using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Rehear.Evc.Audio;
using Rehear.Evc.Config;
using Rehear.Evc.Contracts;
using Rehear.Evc.Presentation;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

[InitializeOnLoad]
internal static class RehearLocalRecording
{
    const string EnabledKey = "Rehear.LocalRecording.Enabled";
    const string HttpKey = "Rehear.LocalRecording.PreviousHttp";
    const string Request = "Temp/RehearLocalRecording.request";
    static string PreferenceKey => EnabledKey + ":" + Application.dataPath;
    static FieldInfo colorPassRegistered;
    static MethodInfo registerColorPass, unregisterColorPass;
    static PropertyInfo compositionManagerActive;
    static bool suppressedColorPass;
    static System.Diagnostics.Process localServer;
    static bool comparingReplyModels;
    static LocalServerHealth verifiedServer;
    static readonly SemaphoreSlim serverStartup = new SemaphoreSlim(1, 1);
    static readonly HttpClient healthClient = new HttpClient(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false
    }) { Timeout = TimeSpan.FromSeconds(1) };
    static RehearLocalRecording()
    {
        SessionState.SetBool(EnabledKey, EditorPrefs.GetBool(PreferenceKey, SessionState.GetBool(EnabledKey, false)));
        Apply();
        EditorApplication.delayCall += ConfigureEditorRendering;
        EditorApplication.playModeStateChanged += state => {
            if (state == PlayModeStateChange.ExitingEditMode || state == PlayModeStateChange.EnteredPlayMode) Apply();
            if (state == PlayModeStateChange.EnteredPlayMode) EditorApplication.delayCall += ConfigureActiveScene;
            if (state == PlayModeStateChange.EnteredEditMode) EditorApplication.delayCall += ConfigureEditorRendering;
        };
        SceneManager.activeSceneChanged += (_, _) => EditorApplication.delayCall += ConfigureActiveScene;
        EditorApplication.quitting += RestoreHttpSetting;
        EditorApplication.update += Poll;
    }

    [MenuItem("Rehear/PC Recording/Use Local AI Server")]
    static void Enable()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Stop Play mode before changing the recording server.");
        EditorPrefs.SetBool(PreferenceKey, true);
        SessionState.SetBool(EnabledKey, true);
        Apply();
        Debug.Log("[Local Recording] PC uses local Azure/Qwen. The server starts when needed. Web reports are not saved.");
    }

    [MenuItem("Rehear/PC Recording/Restore Production Server")]
    static void Restore()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) return;
        EditorPrefs.SetBool(PreferenceKey, false);
        SessionState.SetBool(EnabledKey, false);
        RestoreHttpSetting();
        Apply();
    }

    [MenuItem("Rehear/PC Recording/Compare Live Reply Models")]
    static async void CompareLiveReplyModels()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode || comparingReplyModels) return;
        comparingReplyModels = true;
        const string resultPath = "Temp/RehearLiveReplyComparison.txt";
        try
        {
            File.WriteAllText(resultPath, "Running.");
            var root = Directory.GetParent(Application.dataPath).FullName;
            var python = Path.Combine(root, "Server/AzureSpeech/.venv/Scripts/python.exe");
            var script = Path.Combine(root, "Tools/Study/compare_live_reply_providers.py");
            var start = new System.Diagnostics.ProcessStartInfo
            {
                FileName = python,
                Arguments = "\"" + script + "\"",
                WorkingDirectory = root,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            start.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
            using var process = System.Diagnostics.Process.Start(start);
            if (process == null) throw new InvalidOperationException("The comparison could not be started.");
            var output = await process.StandardOutput.ReadToEndAsync();
            process.WaitForExit();
            File.WriteAllText(resultPath, output + Environment.NewLine + "Exit code: " + process.ExitCode);
            Debug.Log("[Local Recording] Live reply comparison saved to " + resultPath);
        }
        catch (Exception error)
        {
            File.WriteAllText(resultPath, "Comparison failed: " + error.GetType().Name);
        }
        finally { comparingReplyModels = false; }
    }

    static void RestoreHttpSetting()
    {
        int previous = SessionState.GetInt(HttpKey, -1);
        if (previous < 0) return;
        PlayerSettings.insecureHttpOption = (InsecureHttpOption)previous;
        SessionState.SetInt(HttpKey, -1);
    }

    static void Apply()
    {
        bool enabled = SessionState.GetBool(EnabledKey, false);
        if (enabled && !AssetDatabase.IsAssetImportWorkerProcess())
        {
            if (SessionState.GetInt(HttpKey, -1) < 0)
                SessionState.SetInt(HttpKey, (int)PlayerSettings.insecureHttpOption);
            if (PlayerSettings.insecureHttpOption == InsecureHttpOption.NotAllowed)
                PlayerSettings.insecureHttpOption = InsecureHttpOption.DevelopmentOnly;
        }
        EvcEnvironmentConfig.UseLocalRecordingServer = enabled;
        EvcEnvironmentConfig.EnsureLocalRecordingReadyAsync = EnsureServerReadyAsync;
        AzureSpeechConfig.EditorLoopbackBaseUrl = enabled ? EvcEnvironmentConfig.LocalRecordingBaseUrl + "/odi/xreal_rehear/evc" : null;
    }

    static async void ConfigureActiveScene()
    {
        ConfigureEditorRendering();
        if (!EditorApplication.isPlaying || !EvcEnvironmentConfig.UseLocalRecordingServer ||
            SceneManager.GetActiveScene().name != AudienceExperiment.LauncherScene) return;
        try { await EnsureServerReadyAsync(Application.exitCancellationToken); }
        catch (OperationCanceledException) { }
        catch (EvcApiException error) { Debug.LogWarning("[Local Recording] " + error.Message); }
    }

    static async Task EnsureServerReadyAsync(CancellationToken cancellationToken)
    {
        await serverStartup.WaitAsync(cancellationToken);
        try { await EnsureServerReadyCoreAsync(cancellationToken); }
        finally { serverStartup.Release(); }
    }

    static async Task EnsureServerReadyCoreAsync(CancellationToken cancellationToken)
    {
        const string baseUrl = EvcEnvironmentConfig.DefaultLocalRecordingBaseUrl;
        // Explicit test overrides manage their own backend and may use a different contract.
        if (EvcEnvironmentConfig.LocalRecordingBaseUrl.TrimEnd('/') != baseUrl) return;
        if (await IsServerReadyAsync(baseUrl, cancellationToken)) return;

        if (localServer == null || localServer.HasExited)
        {
            localServer?.Dispose();
            localServer = null;
            var root = Path.GetDirectoryName(Application.dataPath);
            var python = Path.Combine(root, "Server/AzureSpeech/.venv/Scripts/python.exe");
            var script = Path.Combine(root, "Server/LocalRecording/server.py");
            if (!File.Exists(python) || !File.Exists(script))
                throw ServerNotReady("The local server script or AzureSpeech Python environment is missing.");

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                localServer = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = python,
                    Arguments = "\"" + script + "\"",
                    WorkingDirectory = root,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            }
            catch (System.ComponentModel.Win32Exception error)
            {
                throw ServerNotReady("Python could not be launched.", error);
            }
            if (localServer == null) throw ServerNotReady("Python could not be launched.");
            Debug.Log($"[Local Recording] Started local AI server process {localServer.Id} for {baseUrl}.");
        }

        var wait = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            await Task.Delay(250, cancellationToken);
            if (await IsServerReadyAsync(baseUrl, cancellationToken))
            {
                Debug.Log("[Local Recording] Azure/Qwen server is ready at " + baseUrl);
                return;
            }
            if (localServer.HasExited)
                throw ServerNotReady($"Python exited during startup (code {localServer.ExitCode}). Run server.py --check to verify setup.");
        } while (wait.Elapsed < TimeSpan.FromSeconds(25));

        throw ServerNotReady("The local server did not become ready within 25 seconds.");
    }

    static async Task<bool> IsServerReadyAsync(string baseUrl, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await healthClient.GetAsync(baseUrl + "/health", cancellationToken);
        }
        catch (HttpRequestException) { return false; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return false; }

        using (response)
        {
            if (response.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable) return false;
            if (response.IsSuccessStatusCode)
            {
                try
                {
                    var health = JsonUtility.FromJson<LocalServerHealth>(await response.Content.ReadAsStringAsync());
                    if (health?.service == "rehear-local-recording" && health.ready && !health.mock)
                    {
                        if (health.slide_upload_unlimited)
                        {
                            // Keep the server validated at registration throughout this participant's A/B pair.
                            // Source edits apply to the next participant and do not invalidate a running backend.
                            if (HasActiveStudy && verifiedServer != null && health.process_id == verifiedServer.process_id &&
                                health.source_revision == verifiedServer.source_revision && health.script_path == verifiedServer.script_path)
                                return true;
                            if (health.source_revision == SourceRevision())
                            {
                                verifiedServer = health;
                                return true;
                            }
                        }
                        await StopOutdatedServerAsync(health, cancellationToken);
                        return false;
                    }
                }
                catch (ArgumentException) { }
            }
            throw ServerNotReady($"{baseUrl}/health returned HTTP {(int)response.StatusCode} without a ready local recording server.");
        }
    }

    static string SourceRevision()
    {
        var root = Path.GetDirectoryName(Application.dataPath);
        var folders = new[] { "Server/LocalRecording", "Builds/ServerReview/sushisite/sushi-fast/odi/EVC" };
        var paths = folders.SelectMany(folder => Directory.GetFiles(Path.Combine(root, folder), "*.py", SearchOption.AllDirectories))
            .Select(path => path.Substring(root.Length + 1).Replace('\\', '/')).OrderBy(path => path, StringComparer.Ordinal);
        using var sha = SHA256.Create();
        string Hex(byte[] bytes) => BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        var manifest = new StringBuilder();
        foreach (var path in paths) manifest.Append(path).Append(':').Append(Hex(File.ReadAllBytes(Path.Combine(root, path)))).Append('\n');
        return Hex(Encoding.UTF8.GetBytes(manifest.ToString()));
    }

    static bool HasActiveStudy => EditorApplication.isPlaying && AudienceExperiment.Study != null &&
        !AudienceExperiment.IsComplete && !AudienceExperiment.Aborted;

    static async Task StopOutdatedServerAsync(LocalServerHealth health, CancellationToken cancellationToken)
    {
        // Never replace a backend beneath a participant, including between A/B rounds.
        if (EditorApplication.isPlaying &&
            (SceneManager.GetActiveScene().name != AudienceExperiment.LauncherScene ||
             HasActiveStudy))
            throw ServerNotReady("Local server code changed. Finish or stop this study before restarting the server.");
        var script = Path.GetFullPath(Path.Combine(Application.dataPath, "../Server/LocalRecording/server.py"));
        if (health.process_id <= 0 || string.IsNullOrEmpty(health.script_path) ||
            !string.Equals(Path.GetFullPath(health.script_path), script, StringComparison.OrdinalIgnoreCase))
            throw ServerNotReady("An older local server cannot be verified. Restart the local recording server before starting a study.");
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(health.process_id);
            if (!process.ProcessName.StartsWith("python", StringComparison.OrdinalIgnoreCase))
                throw ServerNotReady("The local server process identity changed. Stop and verify the server before starting a study.");
            cancellationToken.ThrowIfCancellationRequested();
            process.Kill();
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (!process.HasExited && wait.Elapsed < TimeSpan.FromSeconds(5))
                await Task.Delay(100, cancellationToken);
            if (!process.HasExited) throw ServerNotReady("The outdated local server did not stop.");
        }
        catch (ArgumentException) { /* Already exited. */ }
        localServer?.Dispose();
        localServer = null;
        verifiedServer = null;
        Debug.Log("[Local Recording] Replacing outdated local server before study startup.");
    }

    static EvcApiException ServerNotReady(string message, Exception inner = null) =>
        new EvcApiException(EvcErrorKind.Network, "local_recording_not_ready", 0, message, inner);

    [Serializable]
    sealed class LocalServerHealth
    {
        public string service = null;
        public bool ready = false;
        public bool mock = false;
        public string source_revision = null;
        public bool slide_upload_unlimited = false;
        public int process_id = 0;
        public string script_path = null;
    }

    static void ConfigureEditorRendering()
    {
        if (AssetDatabase.IsAssetImportWorkerProcess()) return;
        var renderGraph = GraphicsSettings.GetRenderPipelineSettings<RenderGraphSettings>();
        if (renderGraph == null || !renderGraph.enableRenderCompatibilityMode)
        {
            RestoreEditorRendering();
            return;
        }
        if (colorPassRegistered != null) return;

        const string name = "Unity.XR.CompositionLayers.Emulation.EmulationColorScaleBiasPass";
        var pass = AppDomain.CurrentDomain.GetAssemblies()
            .Select(assembly => assembly.GetType(name))
            .FirstOrDefault(type => type != null);
        var execute = pass?.GetMethod("Execute", BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public);
        if (execute == null || execute.GetBaseDefinition().DeclaringType != pass) return;

        const BindingFlags staticMember = BindingFlags.Static | BindingFlags.NonPublic;
        var registered = pass.GetField("s_InjectPassRegistered", staticMember);
        var unregister = pass.GetMethod("UnregisterScriptableRendererPass", staticMember);
        var register = pass.GetMethod("RegisterScriptableRendererPass", staticMember);
        if (registered == null || unregister == null || register == null) return;
        colorPassRegistered = registered;
        unregisterColorPass = unregister;
        registerColorPass = register;
        compositionManagerActive = pass.Assembly.GetType("Unity.XR.CompositionLayers.Services.CompositionLayerManager")
            ?.GetProperty("ManagerActive", staticMember);
        RenderPipelineManager.beginContextRendering += SuppressUnsupportedColorPass;
    }

    static void SuppressUnsupportedColorPass(ScriptableRenderContext context, List<Camera> cameras)
    {
        if (colorPassRegistered?.GetValue(null) is not true) return;
        // The package can register its emulation pass again when the XR manager restarts.
        // It has no executable compatibility-mode implementation.
        unregisterColorPass.Invoke(null, null);
        if (!suppressedColorPass)
            Debug.Log("[Study] Disabled unsupported XR color pass in Unity Editor compatibility mode.");
        suppressedColorPass = true;
    }

    static void RestoreEditorRendering()
    {
        if (colorPassRegistered == null) return;
        RenderPipelineManager.beginContextRendering -= SuppressUnsupportedColorPass;
        if (suppressedColorPass && compositionManagerActive?.GetValue(null) is true)
            registerColorPass.Invoke(null, null);
        suppressedColorPass = false;
        colorPassRegistered = null;
    }

    static void Poll()
    {
        if (!File.Exists(Request) || EditorApplication.isCompiling || EditorApplication.isUpdating ||
            EditorApplication.isPlayingOrWillChangePlaymode || AssetDatabase.IsAssetImportWorkerProcess()) return;
        var command = File.ReadAllText(Request).Trim();
        File.Delete(Request);
        try
        {
            if (command == "enable") Enable();
            else if (command == "disable") Restore();
            else if (command == "compare-live-reply") CompareLiveReplyModels();
            else throw new InvalidOperationException("Unknown recording command.");
            File.WriteAllText("Temp/RehearLocalRecording.txt", "PASS: " + command);
        }
        catch (Exception error) { File.WriteAllText("Temp/RehearLocalRecording.txt", "FAIL: " + error.Message); }
    }
}
