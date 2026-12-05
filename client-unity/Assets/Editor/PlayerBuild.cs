using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Relay.EditorTools
{
    /// <summary>
    /// 검증용 실행 파일 빌드. 씬 빌드(Relay/Build Main Scene)와 달리 플레이어를 만든다.
    /// batch: Unity -executeMethod Relay.EditorTools.PlayerBuild.Build (Windows)
    ///        Unity -executeMethod Relay.EditorTools.PlayerBuild.BuildMac (macOS, Mac Build Support 모듈 필요)
    ///        Unity -executeMethod Relay.EditorTools.PlayerBuild.BuildLinux (Linux x86_64, Linux Build Support 모듈 필요)
    /// </summary>
    public static class PlayerBuild
    {
        private const string Output = "Builds/Win64/RelayPong.exe";
        private const string MacOutput = "Builds/Mac/RelayPong.app";
        private const string LinuxOutput = "Builds/Linux/RelayPong.x86_64";

        public static void Build() => Run(Output, BuildTarget.StandaloneWindows64);

        public static void BuildLinux() => Run(LinuxOutput, BuildTarget.StandaloneLinux64);

        /// <summary>Intel과 Apple Silicon을 함께 담은 Universal 앱을 만든다.</summary>
        public static void BuildMac()
        {
            // OSXStandalone.UserBuildSettings는 Mac 모듈이 있을 때만 있다. 모듈이 없는 PC에서도 이 파일이 컴파일되도록 이름으로 찾는다.
            System.Type settings = null;
            foreach (var assembly in System.AppDomain.CurrentDomain.GetAssemblies())
                settings ??= assembly.GetType("UnityEditor.OSXStandalone.UserBuildSettings");
            var architecture = settings?.GetProperty("architecture");
            if (architecture == null)
                throw new System.InvalidOperationException("Mac Build Support module is not installed");
            architecture.SetValue(null, System.Enum.Parse(architecture.PropertyType, "x64ARM64"));
            Run(MacOutput, BuildTarget.StandaloneOSX);
        }

        private static void Run(string output, BuildTarget target)
        {
            var options = new BuildPlayerOptions
            {
                scenes = new[] { "Assets/Scenes/Main.unity" },
                locationPathName = output,
                target = target,
                options = BuildOptions.None,
            };
            BuildReport report = BuildPipeline.BuildPlayer(options);
            if (report.summary.result != BuildResult.Succeeded)
                throw new System.InvalidOperationException("Player build failed: " + report.summary.result);
            Debug.Log("PlayerBuild succeeded: " + output);
        }
    }
}
