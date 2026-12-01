// Corgi 버그 주입: 정상 프레임에서 실행 중 오브젝트를 옮겨 규칙 위반을 만들고, 같은 프레임 안에서 캡처한 뒤 원래 위치로 되돌림
// 정답(규칙, 대상 엔진 오브젝트)은 추출 폴더의 truth.json. 조립 시 라벨 인스턴스 id로 변환 (from_engine.py)
// 주입 하나 = 프레임 하나 = 위반 하나. 이동량은 규칙 임계값 초안(ontology/1_rules/README.md)을 넉넉히 넘도록
// R-004 제외: Corgi는 지형이 캐릭터 앞에 그려져(P-03 불성립) 파묻힌 부분이 가려짐
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MoreMountains.CorgiEngine;
using MoreMountains.InventoryEngine;
using MoreMountains.Tools;
using UnityEngine;
using UnityEngine.UI;

namespace GameQa.Extract
{
    public static class CorgiInject
    {
        /// <summary>대상: 클래스와 엔진 오브젝트 (meta의 engine·instance). 화면 경계는 클래스 ScreenBounds만</summary>
        [System.Serializable] class Target { public string @class, engine; public int instance; }
        [System.Serializable] class Violation { public string rule; public List<Target> targets = new List<Target>(); }
        [System.Serializable] class Truth { public List<Violation> violations = new List<Violation>(); }

        /// <summary>적용한 주입: 정답 위반과 되돌리기</summary>
        class Applied
        {
            public Violation Violation;
            public System.Action Undo;
        }

        const float Margin = 0.02f;
        const float SinkItem = 0.7f;        // 아이템 높이 대비 (item_terrain_overlap_max 0.3)
        const float BarLift = 1.0f;         // 캐릭터 높이 대비 추가 거리 (attach_distance 0.5 < 거리 ≤ search_radius 2.0)
        const float OrphanMin = 3.0f;       // 모든 개체와의 거리 하한 (search_radius 2.0)
        const float HudOverlap = 0.5f;      // 작은 요소 너비 대비 겹침 (hud_overlap_min 0.02 < 겹침 < hud_contain_min 0.95)
        const float TextOut = 0.5f;         // 화면 밖으로 나가는 텍스트 비율

        static readonly (string rule, System.Func<Applied> inject)[] Injectors =
        {
            ("R-005", Bury), ("R-002", LiftBar), ("R-001", OrphanBar), ("R-009", OverlapHud), ("R-010", PushText),
        };

        /// <summary>현재 프레임에 주입마다 추출 폴더 하나. 반환: (폴더 이름, 결과). 대상이 없는 주입은 건너뜀</summary>
        public static List<(string folder, string result)> Run(string root, string baseFolder)
        {
            var results = new List<(string, string)>();
            foreach (var (rule, inject) in Injectors)
            {
                var folder = $"{baseFolder}_{rule}";
                Applied applied;
                try { applied = inject(); }
                catch (System.Exception e) { results.Add((folder, "skipped: 주입 오류 " + e.Message)); continue; }
                if (applied == null) continue;
                try
                {
                    Canvas.ForceUpdateCanvases();
                    var dir = Path.Combine(root, folder);
                    var summary = CorgiCapture.Run(dir);
                    var truth = new Truth();
                    truth.violations.Add(applied.Violation);
                    File.WriteAllText(Path.Combine(dir, "truth.json"), JsonUtility.ToJson(truth, true));
                    results.Add((folder, "ok: " + summary));
                }
                catch (System.Exception e) { results.Add((folder, "skipped: 추출 오류 " + e.Message)); }
                finally
                {
                    applied.Undo();
                    Canvas.ForceUpdateCanvases();
                }
            }
            return results;
        }

        static Target T(string cls, Object owner) => new Target { @class = cls, engine = Capture.PathOf(owner), instance = owner.GetInstanceID() };
        static Violation V(string rule, params Target[] targets) => new Violation { rule = rule, targets = targets.ToList() };

        static Applied Move(Transform t, Vector3 delta, Violation v)
        {
            var before = t.position;
            t.position = before + delta;
            return new Applied { Violation = v, Undo = () => t.position = before };
        }

        // 월드: 메인 카메라 화면 비율 좌표

        static bool Inside(Bounds b)
        {
            var cam = Camera.main;
            var lo = cam.WorldToViewportPoint(b.min);
            var hi = cam.WorldToViewportPoint(b.max);
            return lo.x >= Margin && lo.y >= Margin && hi.x <= 1 - Margin && hi.y <= 1 - Margin;
        }

        /// <summary>그림 영역: 스프라이트·메시 렌더러 합 (파티클·트레일·라인 제외). skipWeapons: 들고 있는 무기 제외</summary>
        static Bounds? DrawnBounds(Component c, bool skipWeapons)
        {
            Bounds? b = null;
            foreach (var r in c.GetComponentsInChildren<Renderer>())
            {
                if (!r.enabled || !r.gameObject.activeInHierarchy || r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
                if (r.bounds.size.x <= 0 || r.bounds.size.y <= 0) continue;
                if (skipWeapons && r.GetComponentInParent<Weapon>() != null) continue;
                if (b == null) b = r.bounds;
                else { var x = b.Value; x.Encapsulate(r.bounds); b = x; }
            }
            return b;
        }

        static Character Player() => LevelManager.Instance.Players[0];

        static int SolidMask(CorgiController c) => c.PlatformMask & ~CorgiMapping.OneWayMask(c);

        /// <summary>y 높이 바로 아래 양옆이 고체 지형 (추정 지형의 양쪽 막힘 조건)</summary>
        static bool Flanked(Bounds b, float surface, int solid)
        {
            float y = surface - 0.25f * b.size.y;
            return Physics2D.OverlapPoint(new Vector2(b.min.x - 0.1f * b.size.x, y), solid) != null
                && Physics2D.OverlapPoint(new Vector2(b.max.x + 0.1f * b.size.x, y), solid) != null
                && Physics2D.OverlapPoint(new Vector2(b.center.x, y), solid) != null;
        }

        /// <summary>R-005: 화면 안 아이템 하나를 아래쪽 고체 지형 안으로 내림</summary>
        static Applied Bury()
        {
            int solid = SolidMask(Player().GetComponent<CorgiController>());
            foreach (var item in Object.FindObjectsByType<PickableItem>(FindObjectsSortMode.InstanceID))
            {
                var b = DrawnBounds(item, false);
                if (b == null || !Inside(b.Value)) continue;
                var hit = Physics2D.Raycast(b.Value.center, Vector2.down, Mathf.Infinity, solid);
                if (hit.collider == null || !Flanked(b.Value, hit.point.y, solid)) continue;
                float drop = hit.point.y - SinkItem * b.Value.size.y - b.Value.min.y;
                return Move(item.transform, new Vector3(0, drop, 0), V("R-005", T("LooseObject", item)));
            }
            return null;
        }

        const System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        static readonly System.Reflection.FieldInfo ProgressBarField = typeof(MMHealthBar).GetField("_progressBar", Hidden);
        static readonly System.Reflection.FieldInfo FollowField = typeof(MMHealthBar).GetField("_followTransform", Hidden);

        /// <summary>화면 안에 보이는 체력바와 그 캐릭터. root: 옮길 Transform (캐릭터를 따라가는 오브젝트), drawn: 그려진 Graphic 영역</summary>
        static IEnumerable<(MMHealthBar bar, Transform root, Bounds drawn, Character owner, Bounds body)> Bars()
        {
            foreach (var h in Object.FindObjectsByType<MMHealthBar>(FindObjectsSortMode.InstanceID))
            {
                var p = ProgressBarField.GetValue(h) as MMProgressBar;
                var owner = h.GetComponent<Character>();
                if (p == null || owner == null) continue;
                var graphics = p.GetComponentsInChildren<Graphic>().Where(g => g.enabled && g.gameObject.activeInHierarchy).ToList();
                var body = DrawnBounds(owner, true);
                if (graphics.Count == 0 || body == null || !Inside(body.Value)) continue;
                var drawn = new Bounds(graphics[0].rectTransform.position, Vector3.zero);
                foreach (var g in graphics)
                {
                    var corners = new Vector3[4];
                    g.rectTransform.GetWorldCorners(corners);
                    foreach (var c in corners) drawn.Encapsulate(c);
                }
                if (!Inside(drawn)) continue;
                var follow = FollowField.GetValue(h) as MMFollowTarget;
                yield return (h, follow != null ? follow.transform : p.transform, drawn, owner, body.Value);
            }
        }

        /// <summary>R-002: 체력바를 캐릭터 위로 더 띄움</summary>
        static Applied LiftBar()
        {
            foreach (var (bar, root, drawn, owner, body) in Bars())
            {
                var delta = new Vector3(0, BarLift * body.size.y, 0);
                var moved = drawn; moved.center += delta;
                if (!Inside(moved)) continue;
                return Move(root, delta, V("R-002", T("HealthBar", bar), T("Character", owner)));
            }
            return null;
        }

        /// <summary>화면 안 개체(캐릭터, 아이템, 무기)의 그림 영역</summary>
        static List<Bounds> Entities()
        {
            var cam = Camera.main;
            var list = new List<Bounds>();
            IEnumerable<Component> all = Object.FindObjectsByType<Character>(FindObjectsSortMode.None).Cast<Component>()
                .Concat(Object.FindObjectsByType<PickableItem>(FindObjectsSortMode.None))
                .Concat(Object.FindObjectsByType<Weapon>(FindObjectsSortMode.None));
            foreach (var c in all)
            {
                var b = DrawnBounds(c, c is Character);
                if (b == null) continue;
                var lo = cam.WorldToViewportPoint(b.Value.min);
                var hi = cam.WorldToViewportPoint(b.Value.max);
                if (hi.x < 0 || lo.x > 1 || hi.y < 0 || lo.y > 1) continue;
                list.Add(b.Value);
            }
            return list;
        }

        /// <summary>distance 정의와 같은 정규화 거리: 표시 아래 가운데 → 개체 위 가운데, 개체 높이로 나눔</summary>
        static float Distance(Bounds display, Bounds entity) =>
            Vector2.Distance(new Vector2(display.center.x, display.min.y), new Vector2(entity.center.x, entity.max.y)) / entity.size.y;

        /// <summary>R-001: 체력바를 모든 개체에서 먼 화면 위치로 옮김</summary>
        static Applied OrphanBar()
        {
            var cam = Camera.main;
            var entities = Entities();
            foreach (var (bar, root, drawn, owner, body) in Bars())
            {
                float best = 0; Vector3 bestDelta = Vector3.zero;
                for (float vx = 0.1f; vx <= 0.9f; vx += 0.05f)
                    for (float vy = 0.15f; vy <= 0.85f; vy += 0.05f)
                    {
                        var target = cam.ViewportToWorldPoint(new Vector3(vx, vy, cam.WorldToViewportPoint(drawn.center).z));
                        var delta = new Vector3(target.x - drawn.center.x, target.y - drawn.center.y, 0);
                        var moved = drawn; moved.center += delta;
                        if (!Inside(moved)) continue;
                        float d = entities.Count == 0 ? float.MaxValue : entities.Min(e => Distance(moved, e));
                        if (d > best) { best = d; bestDelta = delta; }
                    }
                if (best < OrphanMin) continue;
                return Move(root, bestDelta, V("R-001", T("HealthBar", bar)));
            }
            return null;
        }

        // 화면 UI: 화면 UI 카메라 비율 좌표

        static Camera ScreenCamera() => Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None)
            .FirstOrDefault(c => c.isRootCanvas && c.renderMode == RenderMode.ScreenSpaceCamera)?.worldCamera;

        /// <summary>ID 렌더에 그려지는 화면 UI (알파 0.5 미만은 ID 렌더에서 버려짐)</summary>
        static bool Shown(Graphic g) =>
            g.enabled && g.gameObject.activeInHierarchy && g.canvas != null && g.canvas.rootCanvas.renderMode == RenderMode.ScreenSpaceCamera
            && g.color.a * g.canvasRenderer.GetInheritedAlpha() >= 0.5f;

        /// <summary>그려지는 사각형의 월드 꼭짓점. 텍스트는 글자 영역, 가로·세로 채움 이미지는 채운 부분만</summary>
        static Vector3[] DrawnCorners(Graphic g)
        {
            if (g is Text text)
            {
                var verts = text.cachedTextGenerator.verts;
                if (verts.Count == 0) return new Vector3[0];
                float scale = 1f / text.pixelsPerUnit;
                Vector2 lo = verts[0].position * scale, hi = lo;
                foreach (var v in verts) { lo = Vector2.Min(lo, v.position * scale); hi = Vector2.Max(hi, v.position * scale); }
                var rt = text.rectTransform;
                return new[] { rt.TransformPoint(lo), rt.TransformPoint(new Vector2(lo.x, hi.y)), rt.TransformPoint(hi), rt.TransformPoint(new Vector2(hi.x, lo.y)) };
            }
            var c = new Vector3[4];
            g.rectTransform.GetWorldCorners(c);
            if (g is Image img && img.type == Image.Type.Filled)
            {
                float f = img.fillAmount;
                if (img.fillMethod == Image.FillMethod.Horizontal)
                {
                    var (l, r) = img.fillOrigin == 0 ? (c[0], Vector3.Lerp(c[0], c[3], f)) : (Vector3.Lerp(c[3], c[0], f), c[3]);
                    var up = c[1] - c[0];
                    c = new[] { l, l + up, r + up, r };
                }
                else if (img.fillMethod == Image.FillMethod.Vertical)
                {
                    var (b, t) = img.fillOrigin == 0 ? (c[0], Vector3.Lerp(c[0], c[1], f)) : (Vector3.Lerp(c[1], c[0], f), c[1]);
                    var right = c[3] - c[0];
                    c = new[] { b, t, t + right, b + right };
                }
            }
            return c;
        }

        static Rect? ViewRect(Camera cam, IEnumerable<Graphic> graphics)
        {
            Rect? r = null;
            foreach (var g in graphics)
            {
                if (!Shown(g)) continue;
                foreach (var c in DrawnCorners(g))
                {
                    var v = (Vector2)cam.WorldToViewportPoint(c);
                    r = r == null ? new Rect(v, Vector2.zero) : Rect.MinMaxRect(Mathf.Min(r.Value.xMin, v.x), Mathf.Min(r.Value.yMin, v.y), Mathf.Max(r.Value.xMax, v.x), Mathf.Max(r.Value.yMax, v.y));
                }
            }
            return r;
        }

        static bool InView(Rect r, float margin = Margin) => r.xMin >= margin && r.yMin >= margin && r.xMax <= 1 - margin && r.yMax <= 1 - margin;

        /// <summary>화면 비율 좌표 변화량 → 월드 이동량 (Transform 깊이 기준)</summary>
        static Vector3 ViewDelta(Camera cam, Transform t, Vector2 d)
        {
            var v = cam.WorldToViewportPoint(t.position);
            return cam.ViewportToWorldPoint(new Vector3(v.x + d.x, v.y + d.y, v.z)) - t.position;
        }

        /// <summary>R-009: HUD 요소 하나를 다른 HUD 요소와 부분적으로 겹치게 옮김. 다른 요소와는 겹치지 않음</summary>
        static Applied OverlapHud()
        {
            var cam = ScreenCamera();
            if (cam == null) return null;
            IEnumerable<Component> all = Object.FindObjectsByType<MMProgressBar>(FindObjectsSortMode.InstanceID).Cast<Component>()
                .Concat(Object.FindObjectsByType<InventoryDisplay>(FindObjectsSortMode.InstanceID))
                .Concat(Object.FindObjectsByType<HeartsGUI>(FindObjectsSortMode.InstanceID));
            var huds = new List<(Component c, Rect r)>();
            foreach (var c in all)
            {
                // 월드 체력바의 MMProgressBar는 HUD가 아님, HUD 안의 HUD는 바깥 단위에 포함
                if (c is MMProgressBar && c.GetComponentInParent<Canvas>()?.rootCanvas.renderMode != RenderMode.ScreenSpaceCamera) continue;
                if (c.transform.parent != null && all.Any(o => o != c && c.transform.IsChildOf(o.transform))) continue;
                var r = ViewRect(cam, c.GetComponentsInChildren<Graphic>());
                if (r != null && r.Value.width > 0 && r.Value.height > 0) huds.Add((c, r.Value));
            }
            foreach (var (a, ra) in huds)
                foreach (var (b, rb) in huds)
                {
                    if (a == b) continue;
                    float ow = HudOverlap * Mathf.Min(ra.width, rb.width);
                    foreach (var side in new[] { -1f, 1f })
                    {
                        var center = new Vector2(rb.center.x + side * ((ra.width + rb.width) / 2 - ow), rb.center.y);
                        var moved = new Rect(center - ra.size / 2, ra.size);
                        if (!InView(moved)) continue;
                        if (huds.Any(o => o.c != a && o.c != b && o.r.Overlaps(moved))) continue;
                        var delta = ViewDelta(cam, a.transform, center - ra.center);
                        return Move(a.transform, delta, V("R-009", T("HUDElement", a), T("HUDElement", b)));
                    }
                }
            return null;
        }

        /// <summary>R-010: 화면 가장자리에 가장 가까운 텍스트를 그 가장자리 밖으로 일부 밀어냄</summary>
        static Applied PushText()
        {
            var cam = ScreenCamera();
            if (cam == null) return null;
            Text best = null; Rect bestRect = default; float bestGap = float.MaxValue;
            foreach (var t in Object.FindObjectsByType<Text>(FindObjectsSortMode.InstanceID))
            {
                if (!Shown(t) || string.IsNullOrWhiteSpace(t.text)) continue;
                var r = ViewRect(cam, new[] { t });
                // 정상 화면의 텍스트는 화면 경계에 닿지 않음 (닿으면 이미 위반)
                if (r == null || r.Value.width <= 0 || !InView(r.Value, 0.001f)) continue;
                float gap = Mathf.Min(r.Value.xMin, r.Value.yMin, 1 - r.Value.xMax, 1 - r.Value.yMax);
                if (gap < bestGap) { best = t; bestRect = r.Value; bestGap = gap; }
            }
            if (best == null) return null;
            var rr = bestRect;
            var candidates = new[]
            {
                (rr.xMin, new Vector2(-(rr.xMin + TextOut * rr.width), 0)),
                (rr.yMin, new Vector2(0, -(rr.yMin + TextOut * rr.height))),
                (1 - rr.xMax, new Vector2(1 - rr.xMax + TextOut * rr.width, 0)),
                (1 - rr.yMax, new Vector2(0, 1 - rr.yMax + TextOut * rr.height)),
            };
            var d = candidates.OrderBy(x => x.Item1).First().Item2;
            return Move(best.transform, ViewDelta(cam, best.transform, d), V("R-010", T("TextLabel", best), new Target { @class = "ScreenBounds", engine = "" }));
        }
    }
}
