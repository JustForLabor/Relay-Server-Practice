using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Relay.EditorTools
{
    /// <summary>
    /// 검증용 실행 파일 빌드. 씬 빌드(Relay/Build Main Scene)와 달리 플레이어를 만든다.
    /// batch: Unity -executeMethod Relay.EditorTools.PlayerBuild.Build
    /// </summary>
    public static class PlayerBuild
    {
        private const string Output = "Builds/Win64/RelayPong.exe";

        public static void Build()
        {
            var scenes = new[] { "Assets/Scenes/Main.unity" };
            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = Output,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None,
            };
            BuildReport report = BuildPipeline.BuildPlayer(options);
            if (report.summary.result != BuildResult.Succeeded)
                throw new System.InvalidOperationException("Player build failed: " + report.summary.result);
            Debug.Log("PlayerBuild succeeded: " + Output);
        }
    }
}
