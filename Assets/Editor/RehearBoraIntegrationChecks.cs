using System;
using System.IO;
using UnityEditor;
using UnityEditor.TestTools.TestRunner.Api;
using UnityEngine;

[InitializeOnLoad]
internal static class RehearBoraIntegrationChecks
{
    private static TestRunnerApi runner;
    static RehearBoraIntegrationChecks() => EditorApplication.update += Poll;
    private static void Poll()
    {
        const string request = "Temp/RehearBoraIntegrationTests.request";
        if (!File.Exists(request) || EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode) return;
        string mode = File.ReadAllText(request).Trim(); File.Delete(request);
        try
        {
            runner = ScriptableObject.CreateInstance<TestRunnerApi>();
            runner.RegisterCallbacks(new Results(mode));
            runner.Execute(new ExecutionSettings(new Filter {
                testMode = mode == "play" ? TestMode.PlayMode : TestMode.EditMode,
                assemblyNames = new[] { mode == "play" ? "Rehear.Evc.Tests.PlayMode" : "Rehear.Evc.Tests.EditMode" }
            }));
        }
        catch (Exception e) { File.WriteAllText("Temp/BoraIntegration-" + mode + ".txt", e.ToString()); }
    }
    private sealed class Results : ICallbacks
    {
        private readonly string mode;
        public Results(string mode) { this.mode = mode; }
        public void RunStarted(ITestAdaptor t) => File.WriteAllText("Temp/BoraIntegration-" + mode + ".txt", "RUNNING");
        public void TestStarted(ITestAdaptor t) { }
        public void TestFinished(ITestResultAdaptor r) { }
        public void RunFinished(ITestResultAdaptor r)
        {
            TestRunnerApi.SaveResultToFile(r, "Temp/BoraIntegration-" + mode + ".xml");
            File.WriteAllText("Temp/BoraIntegration-" + mode + ".txt", $"{r.TestStatus}: passed={r.PassCount}, failed={r.FailCount}, skipped={r.SkipCount}");
        }
    }
}
