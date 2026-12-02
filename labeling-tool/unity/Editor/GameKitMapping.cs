// Unity 2D Game Kit 매핑: 엔진 컴포넌트·충돌 레이어 → 라벨링 클래스 (labeling-tool/labeling_guide_v0.md 기준)
// 규칙 표와 한계는 labeling-tool/README.md
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Gamekit2D;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace GameQa.Extract
{
    public class GameKitMapping : IMapping
    {
        readonly int solid;

        public Camera WorldCamera { get; }
        public Camera ScreenCamera { get; }

        /// <param name="reference">충돌 기준 컨트롤러 (플레이어)</param>
        public GameKitMapping(Camera world, Camera screen, CharacterController2D reference)
        {
            WorldCamera = world;
            ScreenCamera = screen;
            // 가이드 4장: Terrain·Platform은 캐릭터가 서거나 부딪히는 것 (플레이어 착지 레이어)
            solid = reference.groundedLayerMask;
        }

        // 가이드 1장: 이펙트·파티클은 칠하지 않음. 반투명이라 뒤가 보이므로 가리지도 않음 (2-1)
        public bool SeeThrough(Renderer r) => r is ParticleSystemRenderer || r is TrailRenderer;

        // 색 효과: URP 후처리 볼륨
        public IEnumerable<Behaviour> ColorEffects(Camera camera) =>
            Object.FindObjectsByType<Volume>(FindObjectsSortMode.None);

        /// <summary>가이드 4장 5: 아래에서 통과 가능한 발판 (일방 통과 이펙터)</summary>
        internal static bool OneWay(Collider2D c)
        {
            if (!c.usedByEffector) return false;
            var e = c.GetComponent<PlatformEffector2D>();
            return e != null && e.useOneWay;
        }

        public Instance? Classify(Renderer r)
        {
            if (r is LineRenderer) return null;
            Component character = r.GetComponentInParent<PlayerCharacter>();
            if (character == null) character = r.GetComponentInParent<EnemyBehaviour>();
            if (character != null) return new Instance("Character", character);
            Component item = r.GetComponentInParent<HealthPickup>();
            if (item == null) item = r.GetComponentInParent<InventoryItem>();
            if (item == null) item = r.GetComponentInParent<WeaponPickup>();
            if (item == null) item = r.GetComponentInParent<Bullet>();
            if (item != null) return new Instance("LooseObject", item);
            // 콜라이더가 부모에 있는 구조물 (타일맵, 이동 발판, 밀 수 있는 상자 등)
            var collider = r.GetComponentInParent<Collider2D>();
            if (collider == null || collider.isTrigger) return null;
            if ((solid & (1 << collider.gameObject.layer)) == 0) return null;
            return new Instance(OneWay(collider) ? "Platform" : "Terrain", collider);
        }

        public IEnumerable<Unit> WorldUnits() => Enumerable.Empty<Unit>();

        public IEnumerable<Unit> ScreenUnits(IReadOnlyList<Graphic> visible)
        {
            // 가이드 5장 9: 대화창은 상자 전체가 UIPanel (안의 글자는 아래 TextLabel로 한 번 더)
            var dialogue = visible.Where(g => g.GetComponentInParent<DialogueCanvasController>() != null && !IsText(g)).ToList();
            var dialogueRoot = Object.FindAnyObjectByType<DialogueCanvasController>();
            if (dialogue.Count > 0) yield return new Unit(new Instance("UIPanel", dialogueRoot), dialogue);
            // 가이드 5장 8: HUD는 기능 하나 = 인스턴스 하나
            foreach (var hud in new System.Type[] { typeof(HealthUI), typeof(KeyUI) })
            {
                var root = Object.FindAnyObjectByType(hud) as Component;
                if (root == null) continue;
                var graphics = visible.Where(g => g.transform.IsChildOf(root.transform) && !IsText(g)).ToList();
                if (graphics.Count > 0) yield return new Unit(new Instance("HUDElement", root), graphics);
            }
            // 화면 상단 보스 체력·보호막 막대: 슬라이더 하나 = 인스턴스 하나
            foreach (var group in visible.Where(g => !IsText(g) && g.GetComponentInParent<HealthUI>() == null && g.GetComponentInParent<KeyUI>() == null)
                         .GroupBy(g => g.GetComponentInParent<Slider>()).Where(x => x.Key != null))
                yield return new Unit(new Instance("HUDElement", group.Key), group.ToList());
            // 가이드 5장 10: 글자 덩어리 하나 = 인스턴스 하나 (Text 컴포넌트 단위)
            foreach (var g in visible)
                if (IsText(g)) yield return new Unit(new Instance("TextLabel", g), new[] { g });
        }

        static bool IsText(Graphic g) => g is Text || g is TMP_Text;

        public IEnumerable<Relation> Relations() => Enumerable.Empty<Relation>();
    }

    public static class GameKitCapture
    {
        /// <summary>플레이 모드에서 현재 프레임 추출. 화면 오버레이 캔버스는 추출 동안 UI 카메라로 그림. 반환: 요약</summary>
        public static string Run(string outDir)
        {
            if (!EditorApplication.isPlaying) throw new System.InvalidOperationException("플레이 모드에서 실행");
            var player = Object.FindAnyObjectByType<PlayerCharacter>().GetComponent<CharacterController2D>();
            // 데모 카메라는 MainCamera 태그가 없음. 켜진 카메라 하나 (Cinemachine)
            var world = Object.FindObjectsByType<Camera>(FindObjectsSortMode.None).Single(c => c.enabled);
            var go = new GameObject("GameQaUiCamera");
            var screen = go.AddComponent<Camera>();
            screen.orthographic = true;
            screen.cullingMask = 1 << LayerMask.NameToLayer("UI");
            screen.clearFlags = CameraClearFlags.Nothing;
            screen.enabled = false;
            var canvases = Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None)
                .Where(c => c.isRootCanvas && c.renderMode == RenderMode.ScreenSpaceOverlay).ToList();
            try
            {
                foreach (var c in canvases)
                {
                    c.renderMode = RenderMode.ScreenSpaceCamera;
                    c.worldCamera = screen;
                    c.planeDistance = 1;
                }
                screen.nearClipPlane = 0.1f;
                Canvas.ForceUpdateCanvases();
                // URP 후처리는 볼륨이 없어도 기본 볼륨 프로필로 적용됨. ID 렌더 동안 카메라 후처리를 끔
                var worldData = world.GetUniversalAdditionalCameraData();
                var postProcessing = worldData.renderPostProcessing;
                worldData.renderPostProcessing = false;
                string summary;
                try { summary = Capture.Run(new GameKitMapping(world, screen, player), outDir); }
                finally { worldData.renderPostProcessing = postProcessing; }
                // URP: 배경을 지우지 않는 기본 카메라는 이전 내용이 정해지지 않아 UI 카메라로 원본 화면을 덧그릴 수 없음. 원본 화면은 따로 다시 그림
                SaveFrame(world, canvases, screen, Path.Combine(outDir, "frame.png"));
                return summary;
            }
            finally
            {
                foreach (var c in canvases) c.renderMode = RenderMode.ScreenSpaceOverlay;
                Object.DestroyImmediate(go);
            }
        }

        /// <summary>원본 화면: 화면 UI 캔버스를 월드 카메라 앞에 두고 월드 카메라 하나로 그림 (게임 화면과 같은 합성).
        /// UI 카메라를 쌓는 URP 카메라 스택은 Camera.Render에서 그려지지 않음. 2D 렌더러는 정렬 레이어 순이라 캔버스를 맨 위 레이어로</summary>
        static void SaveFrame(Camera world, IReadOnlyList<Canvas> canvases, Camera screen, string path, int width = 1920, int height = 1080)
        {
            var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32) { antiAliasing = 1 };
            var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
            var top = SortingLayer.layers[SortingLayer.layers.Length - 1].id;
            var saved = canvases.Select(c => (c.planeDistance, c.sortingLayerID, c.sortingOrder)).ToList();
            try
            {
                for (int i = 0; i < canvases.Count; i++)
                {
                    canvases[i].worldCamera = world;
                    canvases[i].planeDistance = world.nearClipPlane + 0.01f * (i + 1);
                    canvases[i].sortingLayerID = top;
                    canvases[i].sortingOrder = short.MaxValue - canvases.Count + i;
                }
                Canvas.ForceUpdateCanvases();
                world.targetTexture = rt;
                world.Render();
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                tex.Apply();
                File.WriteAllBytes(path, tex.EncodeToPNG());
            }
            finally
            {
                world.targetTexture = null;
                RenderTexture.active = null;
                for (int i = 0; i < canvases.Count; i++)
                {
                    canvases[i].worldCamera = screen;
                    (canvases[i].planeDistance, canvases[i].sortingLayerID, canvases[i].sortingOrder) = saved[i];
                }
                Canvas.ForceUpdateCanvases();
                rt.Release();
                Object.DestroyImmediate(rt);
                Object.DestroyImmediate(tex);
            }
        }

        [MenuItem("GameQA/현재 프레임 추출 (Game Kit)")]
        static void Menu()
        {
            var dir = Path.Combine(Path.GetDirectoryName(Application.dataPath), "GameQaCapture", System.DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            Debug.Log($"GameQA: {Run(dir)} → {dir}");
        }
    }
}
