using System;
using System.IO;
using Pong.Game;
using Pong.Protocol;
using Relay.UI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Relay.EditorTools
{
    /// <summary>
    /// Static layout review only. Final approval uses the actual Overlay Canvas in Editor Play.
    /// Each render owns an isolated preview scene; the user's open scene is never changed.
    /// </summary>
    public static class HudPreview
    {
        public static string OutDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RelayPong", "hud-preview");

        [MenuItem("Relay/HUD Preview")]
        public static void Run()
        {
            Directory.CreateDirectory(OutDir);
            Capture("left", 1280, 800, 0);
            Capture("right", 1280, 800, 1);
            Capture("wide", 1600, 900, 0);
            Capture("compact", 960, 600, 1);
            Debug.Log("Static HUD previews: " + OutDir);
        }

        private static void Capture(string name, int width, int height, int slot)
        {
            Scene scene = EditorSceneManager.NewPreviewScene();
            RenderTexture previous = RenderTexture.active;
            RenderTexture target = null;
            Texture2D pixels = null;
            try
            {
                var cameraObject = new GameObject("PreviewCamera", typeof(Camera));
                SceneManager.MoveGameObjectToScene(cameraObject, scene);
                Camera camera = cameraObject.GetComponent<Camera>();
                camera.scene = scene;
                camera.orthographic = true;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = UiKit.Base;
                camera.transform.position = new Vector3(0, 0, -10);
                target = new RenderTexture(width, height, 24);
                camera.targetTexture = target;
                var canvasObject = new GameObject("PreviewCanvas", typeof(RectTransform), typeof(Canvas),
                    typeof(CanvasScaler), typeof(GraphicRaycaster));
                SceneManager.MoveGameObjectToScene(canvasObject, scene);
                var canvas = canvasObject.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = camera;
                canvas.planeDistance = 1;
                var root = UiKit.ResolutionRoot((RectTransform)canvasObject.transform);
                var view = new PongView(camera, root, "Relay Pong", () => { }, () => { });
                var rules = new PongSettings();
                view.Setup(rules, slot);
                view.SetVisible(true);
                view.SetConnectionMetrics("UDP", PongPolicies.Label(1), 40, 10, 5);
                view.Draw(new PongPose { Score0 = 3, Score1 = 2, BallX = 440, BallY = 270,
                    Paddle0Y = 228, Paddle1Y = 372 });
                for (int i = 0; i < 3; i++)
                {
                    Canvas.ForceUpdateCanvases();
                    LayoutRebuilder.ForceRebuildLayoutImmediate(root);
                }
                camera.Render();
                RenderTexture.active = target;
                pixels = new Texture2D(width, height, TextureFormat.RGB24, false);
                pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                pixels.Apply();
                File.WriteAllBytes(Path.Combine(OutDir, name + ".png"), pixels.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = previous;
                EditorSceneManager.ClosePreviewScene(scene);
                if (pixels != null) UnityEngine.Object.DestroyImmediate(pixels);
                if (target != null) UnityEngine.Object.DestroyImmediate(target);
            }
        }
    }
}
