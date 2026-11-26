// Corgi Engine 매핑: 엔진 컴포넌트·충돌 레이어 → 라벨링 클래스 (labeling-tool/labeling_guide_v0.md 기준)
// 규칙 표와 한계는 labeling-tool/README.md
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using MoreMountains.CorgiEngine;
using MoreMountains.InventoryEngine;
using MoreMountains.Tools;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace GameQa.Extract
{
    public class CorgiMapping : IMapping
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly FieldInfo ReticleField = typeof(WeaponAim).GetField("_reticle", Hidden);
        static readonly FieldInfo ProgressBarField = typeof(MMHealthBar).GetField("_progressBar", Hidden);

        readonly int solid, oneWay, stairs;
        readonly HashSet<GameObject> reticles;
        readonly HashSet<GameObject> visionCones;
        readonly IReadOnlyList<string[]> hudGroups;

        public Camera WorldCamera { get; }
        public Camera ScreenCamera { get; }

        /// <param name="reference">충돌 기준 컨트롤러 (플레이어)</param>
        /// <param name="hudGroups">기능 컴포넌트가 없는 HUD 기능 단위 (GameObject 이름 묶음, 가이드 5장 8)</param>
        public CorgiMapping(Camera world, Camera screen, CorgiController reference, IReadOnlyList<string[]> hudGroups)
        {
            WorldCamera = world;
            ScreenCamera = screen;
            this.hudGroups = hudGroups;
            // 가이드 4장: Terrain은 캐릭터가 부딪히는 것, Platform은 아래에서 통과 가능한 것. 계단은 Terrain
            solid = reference.PlatformMask;
            oneWay = OneWayMask(reference);
            stairs = reference.StairsMask;
            // 가이드 5장 7: 조준 표시는 v0에서 칠하지 않음
            reticles = new HashSet<GameObject>(Object.FindObjectsByType<WeaponAim>(FindObjectsSortMode.None)
                .Select(a => ReticleField.GetValue(a) as GameObject).Where(r => r != null));
            visionCones = new HashSet<GameObject>(Object.FindObjectsByType<MMConeOfVision2D>(FindObjectsSortMode.None)
                .Where(v => v.VisionMeshFilter != null).Select(v => v.VisionMeshFilter.gameObject));
        }

        /// <summary>아래에서 통과 가능한 발판 레이어</summary>
        public static int OneWayMask(CorgiController c) => c.OneWayPlatformMask | c.MovingOneWayPlatformMask | c.MidHeightOneWayPlatformMask;

        // 가이드 1장: 이펙트·파티클은 칠하지 않음. 반투명이라 뒤가 보이므로 가리지도 않음 (2-1)
        // 시야 원뿔(MMConeOfVision2D)도 반투명 빛 효과
        public bool SeeThrough(Renderer r) => r is ParticleSystemRenderer || r is TrailRenderer || visionCones.Contains(r.gameObject);

        // 데모 카메라의 색 효과: 후처리 (Post Processing v2)
        public IEnumerable<Behaviour> ColorEffects(Camera camera) =>
            camera.GetComponents<Behaviour>().Where(b => b.GetType().Name == "PostProcessLayer");

        /// <summary>가이드 3장 2: 캐릭터가 들고 있는 무기 (소유자 계층 안)</summary>
        static bool Held(Weapon w) => w.Owner != null && w.transform.IsChildOf(w.Owner.transform);

        public Instance? Classify(Renderer r)
        {
            // 가이드 4장: 줄은 칠하지 않음. 5장 7: 조준 표시는 v0에서 칠하지 않음
            if (r is LineRenderer) return null;
            if (reticles.Contains(r.gameObject)) return null;
            // 무기는 캐릭터 아래에 붙으므로 캐릭터보다 먼저
            var weapon = r.GetComponentInParent<Weapon>();
            if (weapon != null && Held(weapon)) return new Instance("Equipment", weapon);
            var character = r.GetComponentInParent<Character>();
            if (character != null) return new Instance("Character", character);
            Component item = r.GetComponentInParent<PickableItem>();
            if (item == null) item = r.GetComponentInParent<ItemPicker>();
            if (item != null) return new Instance("LooseObject", item);
            // 콜라이더가 부모에 있는 구조물 (이동 발판 등)
            var collider = r.GetComponentInParent<Collider2D>();
            if (collider == null) return null;
            int bit = 1 << collider.gameObject.layer;
            // 컨트롤러는 레이캐스트로 충돌을 판정하므로 queriesHitTriggers면 트리거 콜라이더도 부딪힘
            if ((!collider.isTrigger || Physics2D.queriesHitTriggers) && (solid & bit) != 0)
                return new Instance((oneWay & bit) != 0 && (stairs & bit) == 0 ? "Platform" : "Terrain", collider);
            return null;
        }

        IEnumerable<(MMHealthBar, MMProgressBar)> HealthBars() =>
            Object.FindObjectsByType<MMHealthBar>(FindObjectsSortMode.None)
                .Select(h => (h, ProgressBarField.GetValue(h) as MMProgressBar)).Where(p => p.Item2 != null);

        public IEnumerable<Unit> WorldUnits() =>
            HealthBars().Select(p => new Unit(new Instance("HealthBar", p.Item1), p.Item2.GetComponentsInChildren<Graphic>()));

        public IEnumerable<Unit> ScreenUnits(IReadOnlyList<Graphic> visible)
        {
            // 가이드 5장 9: 알림 팝업은 상자 전체가 UIPanel (안의 글자는 아래 TextLabel로 한 번 더)
            var panels = new Dictionary<Object, List<Graphic>>();
            foreach (var g in visible)
            {
                var popup = g.GetComponentInParent<MMAchievementDisplayItem>();
                if (popup == null) continue;
                if (!panels.TryGetValue(popup, out var list)) panels[popup] = list = new List<Graphic>();
                list.Add(g);
            }
            foreach (var kv in panels) yield return new Unit(new Instance("UIPanel", kv.Key), kv.Value);

            // 가이드 5장 8: HUD는 기능 하나 = 인스턴스 하나. 기능 컴포넌트 단위, 없으면 hudGroups
            var roots = new Dictionary<Object, List<Graphic>>();
            var groupKeys = new Dictionary<string[], Object>();
            foreach (var g in visible)
            {
                if (g.GetComponentInParent<MMAchievementDisplayItem>() != null) continue;
                Component root = g.GetComponentInParent<MMProgressBar>();
                if (root == null) root = g.GetComponentInParent<InventoryDisplay>();
                if (root == null) root = g.GetComponentInParent<HeartsGUI>();
                Object key = root;
                if (key == null)
                {
                    // 자기 또는 상위 오브젝트 이름이 묶음에 있으면 그 묶음. 처음 찾은 오브젝트가 대표
                    foreach (var names in hudGroups)
                    {
                        var match = Ancestors(g.transform).FirstOrDefault(t => names.Contains(t.name));
                        if (match == null) continue;
                        if (!groupKeys.TryGetValue(names, out key)) groupKeys[names] = key = match;
                        break;
                    }
                }
                if (key == null) continue;
                if (!roots.TryGetValue(key, out var list)) roots[key] = list = new List<Graphic>();
                list.Add(g);
            }
            foreach (var kv in roots) yield return new Unit(new Instance("HUDElement", kv.Key), kv.Value);
            // 가이드 5장 10: 글자 덩어리 하나 = 인스턴스 하나 (Text 컴포넌트 단위)
            foreach (var g in visible)
                if (g is Text) yield return new Unit(new Instance("TextLabel", g), new[] { g });
        }

        static IEnumerable<Transform> Ancestors(Transform t)
        {
            for (; t != null; t = t.parent) yield return t;
        }

        public IEnumerable<Relation> Relations()
        {
            // 가이드 6장: attachedTo Equipment → Character, represents HealthBar → 대상
            foreach (var w in Object.FindObjectsByType<Weapon>(FindObjectsSortMode.None))
                if (Held(w)) yield return new Relation("attachedTo", new Instance("Equipment", w), new Instance("Character", w.Owner));
            foreach (var (h, _) in HealthBars())
            {
                var target = h.GetComponent<Character>();
                if (target != null) yield return new Relation("represents", new Instance("HealthBar", h), new Instance("Character", target));
            }
        }
    }

    public static class CorgiCapture
    {
        // 데모 HUD 중 기능 컴포넌트가 없는 묶음. Retro: 아바타 머리·배경, RetroAdventure: 점수(배경·아이콘·숫자)
        static readonly string[][] DemoHudGroups = { new[] { "AvatarHead", "AvatarBackground" }, new[] { "ScoreStars" } };

        /// <summary>플레이 모드에서 현재 프레임 추출. 반환: 요약</summary>
        public static string Run(string outDir)
        {
            if (!EditorApplication.isPlaying) throw new System.InvalidOperationException("플레이 모드에서 실행");
            var player = LevelManager.Instance.Players[0].GetComponent<CorgiController>();
            var screen = Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None)
                .FirstOrDefault(c => c.isRootCanvas && c.renderMode == RenderMode.ScreenSpaceCamera)?.worldCamera;
            return Capture.Run(new CorgiMapping(Camera.main, screen, player, DemoHudGroups), outDir);
        }

        [MenuItem("GameQA/현재 프레임 추출")]
        static void Menu()
        {
            var dir = Path.Combine(Path.GetDirectoryName(Application.dataPath), "GameQaCapture", System.DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            Debug.Log($"GameQA: {Run(dir)} → {dir}");
        }
    }
}
