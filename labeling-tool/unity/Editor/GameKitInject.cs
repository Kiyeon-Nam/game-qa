// Unity 2D Game Kit 버그 주입: 정상 프레임에서 실행 중 오브젝트를 옮겨 규칙 위반을 만들고, 같은 프레임 안에서 캡처한 뒤 원래 위치로 되돌림
// 정답(규칙, 대상 엔진 오브젝트)은 추출 폴더의 truth.json. 조립 시 라벨 인스턴스 id로 변환 (from_engine.py)
// 주입 하나 = 프레임 하나 = 위반 하나. 이동량은 규칙 임계값 초안(ontology/1_rules/README.md)을 넉넉히 넘도록
// R-004: Game Kit은 지형이 개체 뒤에 그려짐 (P-03 성립)
// 화면 UI는 오버레이 캔버스 (화면 픽셀 좌표). 추출 중에만 UI 카메라로 그림 (GameKitCapture)
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Gamekit2D;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace GameQa.Extract
{
    public static class GameKitInject
    {
        /// <summary>대상: 클래스와 엔진 오브젝트 (meta의 engine·instance). 화면 경계는 클래스 ScreenBounds만</summary>
        [System.Serializable] class Target { public string @class, engine; public int instance; }
        [System.Serializable] class Violation { public string rule; public List<Target> targets = new List<Target>(); }
        [System.Serializable] class Truth { public List<Violation> violations = new List<Violation>(); }

        class Applied
        {
            public Violation Violation;
            public System.Action Undo;
            /// <summary>보이는 면적을 확인할 월드 대상 (지형 안으로 내린 개체). 지형이 앞에 그려져 가려지면 버그가 보이지 않음</summary>
            public Object Visible;
        }

        [System.Serializable] class MetaWorld { public int id, instance; public int[] color; }
        [System.Serializable] class MetaUi { public string mask; public int instance; }
        [System.Serializable] class Meta { public string world_ids; public List<MetaWorld> world = new List<MetaWorld>(); public List<MetaUi> ui = new List<MetaUi>(); }

        const float VisibleMin = 0.9f;      // 주입 후 보이는 면적 / 정상 프레임 면적 하한

        /// <summary>정상 프레임 추출 폴더 (주입 위치 계산과 보이는 면적 비교에 사용)</summary>
        static string normalDir;

        static Meta ReadMeta(string dir) => JsonUtility.FromJson<Meta>(File.ReadAllText(Path.Combine(dir, "meta.json")));

        static Color32[] Pixels(string path, out int width, out int height)
        {
            var t = new Texture2D(2, 2);
            t.LoadImage(File.ReadAllBytes(path));
            (width, height) = (t.width, t.height);
            var px = t.GetPixels32();
            Object.DestroyImmediate(t);
            return px;
        }

        /// <summary>추출 폴더의 월드 ID 렌더에서 대상 엔진 오브젝트의 픽셀 수</summary>
        static int Area(string dir, Object owner)
        {
            var meta = ReadMeta(dir);
            var e = meta.world.Find(w => w.instance == owner.GetInstanceID());
            if (e == null) return 0;
            var c = e.color;
            return Pixels(Path.Combine(dir, meta.world_ids), out _, out _).Count(p => p.r == c[0] && p.g == c[1] && p.b == c[2]);
        }

        /// <summary>정상 프레임 화면 UI 단위의 보이는 영역 (화면 비율 좌표). 키: 엔진 오브젝트 인스턴스 id. 사각형은 투명 여백을 포함해 실제 그림보다 큼</summary>
        static Dictionary<int, Rect> UiRects(string dir)
        {
            var rects = new Dictionary<int, Rect>();
            foreach (var u in ReadMeta(dir).ui)
            {
                var px = Pixels(Path.Combine(dir, u.mask), out var w, out var h);
                int x0 = w, y0 = h, x1 = -1, y1 = -1;
                for (int i = 0; i < px.Length; i++)
                {
                    if (px[i].r <= 127) continue;
                    int x = i % w, y = i / w;  // 텍스처 y는 아래에서 위
                    x0 = Mathf.Min(x0, x); x1 = Mathf.Max(x1, x); y0 = Mathf.Min(y0, y); y1 = Mathf.Max(y1, y);
                }
                if (x1 >= 0) rects[u.instance] = Rect.MinMaxRect((float)x0 / w, (float)y0 / h, (float)(x1 + 1) / w, (float)(y1 + 1) / h);
            }
            return rects;
        }

        const float Margin = 0.02f;
        const float SinkItem = 0.7f;        // 아이템 높이 대비 (item_terrain_overlap_max 0.3)
        const float SinkCharacter = 0.4f;   // 캐릭터 높이 대비 (char_terrain_overlap_max 0.15)
        const float HudOverlap = 0.5f;      // 작은 요소 너비 대비 겹침 (hud_overlap_min < 겹침 < hud_contain_min 0.95)
        const float TextOut = 0.5f;         // 화면 밖으로 나가는 텍스트 비율

        static readonly (string rule, System.Func<Applied> inject)[] Injectors =
        {
            ("R-004", Embed), ("R-005", Bury), ("R-009", OverlapHud), ("R-010", PushText),
        };

        /// <summary>현재 프레임에 주입마다 추출 폴더 하나. 반환: (폴더 이름, 결과). 대상이 없는 주입은 건너뜀</summary>
        public static List<(string folder, string result)> Run(string root, string baseFolder)
        {
            var results = new List<(string, string)>();
            normalDir = Path.Combine(root, baseFolder);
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
                    var summary = GameKitCapture.Run(dir);
                    if (applied.Visible != null)
                    {
                        int before = Area(normalDir, applied.Visible), after = Area(dir, applied.Visible);
                        if (before == 0 || after < VisibleMin * before)
                        {
                            Directory.Delete(dir, true);
                            results.Add((folder, $"skipped: 주입 대상이 가려짐 (보이는 면적 {after}/{before})"));
                            continue;
                        }
                    }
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

        // 월드: 월드 카메라 화면 비율 좌표

        static Camera WorldCamera() => Object.FindObjectsByType<Camera>(FindObjectsSortMode.None).First(c => c.enabled);

        static bool Inside(Bounds b)
        {
            var cam = WorldCamera();
            var lo = cam.WorldToViewportPoint(b.min);
            var hi = cam.WorldToViewportPoint(b.max);
            return lo.x >= Margin && lo.y >= Margin && hi.x <= 1 - Margin && hi.y <= 1 - Margin;
        }

        /// <summary>그림 영역: 스프라이트·메시 렌더러 합 (파티클·트레일·라인 제외)</summary>
        static Bounds? DrawnBounds(Component c)
        {
            Bounds? b = null;
            foreach (var r in c.GetComponentsInChildren<Renderer>())
            {
                if (!r.enabled || !r.gameObject.activeInHierarchy || r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
                if (r.bounds.size.x <= 0 || r.bounds.size.y <= 0) continue;
                if (b == null) b = r.bounds;
                else { var x = b.Value; x.Encapsulate(r.bounds); b = x; }
            }
            return b;
        }

        /// <summary>고체 지형 충돌체 (일방 발판 제외)</summary>
        static bool Solid(Collider2D c) => !c.isTrigger && !GameKitMapping.OneWay(c);

        /// <summary>from에서 아래로 처음 닿는 고체 지형 (출발점이 안에 있어 거리 0인 것 제외)</summary>
        static RaycastHit2D? Down(Vector2 from, float distance, int mask, Component self) =>
            Physics2D.RaycastAll(from, Vector2.down, distance, mask)
                .Where(h => Solid(h.collider) && h.distance > 0 && (self == null || !h.collider.transform.IsChildOf(self.transform)))
                .Cast<RaycastHit2D?>().FirstOrDefault();

        /// <summary>양옆·가운데 바닥이 같은 높이이고, 바닥이 depth보다 두꺼움.
        /// 타일맵 합성 충돌체는 외곽선이라 점 포함 검사 대신 레이 사용 (다음 외곽선까지가 두께)</summary>
        static bool Flanked(Bounds b, float surface, float depth, int mask, Component self)
        {
            foreach (var x in new[] { b.min.x - 0.1f * b.size.x, b.center.x, b.max.x + 0.1f * b.size.x })
            {
                var top = Down(new Vector2(x, surface + 0.5f * b.size.y), b.size.y, mask, self);
                if (top == null || Mathf.Abs(top.Value.point.y - surface) > 0.1f * b.size.y) return false;
                var bottom = Down(new Vector2(x, top.Value.point.y - 0.01f), depth, mask, self);
                if (bottom != null) return false;
            }
            return true;
        }

        /// <summary>그림 영역을 아래쪽 고체 지형 안으로 높이의 sink만큼 내리는 이동량. 평평하고 충분히 두꺼운 바닥만</summary>
        static float? SinkDelta(Component c, int mask, float sink)
        {
            var b = DrawnBounds(c);
            if (b == null || !Inside(b.Value)) return null;
            var hit = Down(b.Value.center, Mathf.Infinity, mask, c);
            if (hit == null || !Flanked(b.Value, hit.Value.point.y, sink * b.Value.size.y, mask, c)) return null;
            return hit.Value.point.y - sink * b.Value.size.y - b.Value.min.y;
        }

        /// <summary>R-004: 화면 안 캐릭터 하나(적 먼저)를 아래쪽 고체 지형 안으로 내림</summary>
        static Applied Embed()
        {
            var player = PlayerCharacter.PlayerInstance;
            if (player == null) return null;
            int mask = player.GetComponent<CharacterController2D>().groundedLayerMask;
            IEnumerable<Component> characters = Object.FindObjectsByType<EnemyBehaviour>(FindObjectsSortMode.InstanceID).Cast<Component>().Append(player);
            foreach (var c in characters)
            {
                var drop = SinkDelta(c, mask, SinkCharacter);
                if (drop == null) continue;
                var applied = Move(c.transform, new Vector3(0, drop.Value, 0), V("R-004", T("Character", c)));
                applied.Visible = c;
                return applied;
            }
            return null;
        }

        /// <summary>R-005: 화면 안 아이템 하나를 아래쪽 고체 지형 안으로 내림</summary>
        static Applied Bury()
        {
            var player = PlayerCharacter.PlayerInstance;
            if (player == null) return null;
            int mask = player.GetComponent<CharacterController2D>().groundedLayerMask;
            IEnumerable<Component> items = Object.FindObjectsByType<HealthPickup>(FindObjectsSortMode.InstanceID).Cast<Component>()
                .Concat(Object.FindObjectsByType<InventoryItem>(FindObjectsSortMode.InstanceID))
                .Concat(Object.FindObjectsByType<WeaponPickup>(FindObjectsSortMode.InstanceID));
            foreach (var item in items)
            {
                var drop = SinkDelta(item, mask, SinkItem);
                if (drop == null) continue;
                var applied = Move(item.transform, new Vector3(0, drop.Value, 0), V("R-005", T("LooseObject", item)));
                applied.Visible = item;
                return applied;
            }
            return null;
        }

        // 화면 UI: 오버레이 캔버스의 화면 픽셀 → 화면 비율 좌표

        /// <summary>ID 렌더에 그려지는 화면 UI (알파 0.5 미만은 ID 렌더에서 버려짐)</summary>
        static bool Shown(Graphic g) =>
            g.enabled && g.gameObject.activeInHierarchy && g.canvas != null && g.canvas.rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay
            && g.color.a * g.canvasRenderer.GetInheritedAlpha() >= 0.5f;

        /// <summary>그려지는 사각형의 화면 픽셀 꼭짓점. 텍스트는 글자 영역</summary>
        static Vector3[] DrawnCorners(Graphic g)
        {
            if (g is TMP_Text tmp)
            {
                var bounds = tmp.textBounds;
                if (bounds.size.x <= 0) return new Vector3[0];
                var rt = tmp.rectTransform;
                return new[] { rt.TransformPoint(bounds.min), rt.TransformPoint(new Vector3(bounds.min.x, bounds.max.y)), rt.TransformPoint(bounds.max), rt.TransformPoint(new Vector3(bounds.max.x, bounds.min.y)) };
            }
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
            return c;
        }

        static Rect? ViewRect(IEnumerable<Graphic> graphics)
        {
            Rect? r = null;
            foreach (var g in graphics)
            {
                if (!Shown(g)) continue;
                foreach (var c in DrawnCorners(g))
                {
                    var v = new Vector2(c.x / Screen.width, c.y / Screen.height);
                    r = r == null ? new Rect(v, Vector2.zero) : Rect.MinMaxRect(Mathf.Min(r.Value.xMin, v.x), Mathf.Min(r.Value.yMin, v.y), Mathf.Max(r.Value.xMax, v.x), Mathf.Max(r.Value.yMax, v.y));
                }
            }
            return r;
        }

        static bool InView(Rect r, float margin = Margin) => r.xMin >= margin && r.yMin >= margin && r.xMax <= 1 - margin && r.yMax <= 1 - margin;

        static Vector3 ViewDelta(Vector2 d) => new Vector3(d.x * Screen.width, d.y * Screen.height, 0);

        /// <summary>HUD 요소를 옮길 Transform: 캔버스 루트(HealthUI, KeyUI)는 자식 전체, 슬라이더는 자기 자신</summary>
        static List<Transform> Parts(Component c) => c is Slider ? new List<Transform> { c.transform } : c.transform.Cast<Transform>().ToList();

        /// <summary>R-009: HUD 요소 하나를 다른 HUD 요소와 부분적으로 겹치게 옮김. 다른 요소와는 겹치지 않음
        /// 위치는 정상 프레임 UI 마스크의 보이는 영역 기준 (RectTransform은 투명 여백 포함)</summary>
        static Applied OverlapHud()
        {
            var rects = UiRects(normalDir);
            IEnumerable<Component> all = Object.FindObjectsByType<HealthUI>(FindObjectsSortMode.InstanceID).Cast<Component>()
                .Concat(Object.FindObjectsByType<KeyUI>(FindObjectsSortMode.InstanceID))
                .Concat(Object.FindObjectsByType<Slider>(FindObjectsSortMode.InstanceID));
            var huds = all.Where(c => rects.ContainsKey(c.GetInstanceID())).Select(c => (c, r: rects[c.GetInstanceID()])).ToList();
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
                        var parts = Parts(a);
                        var delta = ViewDelta(center - ra.center);
                        var before = parts.Select(p => p.position).ToList();
                        foreach (var p in parts) p.position += delta;
                        return new Applied
                        {
                            Violation = V("R-009", T("HUDElement", a), T("HUDElement", b)),
                            Undo = () => { for (int i = 0; i < parts.Count; i++) parts[i].position = before[i]; },
                        };
                    }
                }
            return null;
        }

        /// <summary>R-010: 화면 가장자리에 가장 가까운 텍스트를 그 가장자리 밖으로 일부 밀어냄</summary>
        static Applied PushText()
        {
            Graphic best = null; Rect bestRect = default; float bestGap = float.MaxValue;
            IEnumerable<Graphic> texts = Object.FindObjectsByType<TMP_Text>(FindObjectsSortMode.InstanceID).Cast<Graphic>()
                .Concat(Object.FindObjectsByType<Text>(FindObjectsSortMode.InstanceID));
            foreach (var t in texts)
            {
                var content = t is TMP_Text tmp ? tmp.text : ((Text)t).text;
                if (!Shown(t) || string.IsNullOrWhiteSpace(content)) continue;
                var r = ViewRect(new[] { t });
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
            return Move(best.transform, ViewDelta(d), V("R-010", T("TextLabel", best), new Target { @class = "ScreenBounds", engine = "" }));
        }
    }
}
