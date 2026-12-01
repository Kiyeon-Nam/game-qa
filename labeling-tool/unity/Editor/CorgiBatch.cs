// Corgi 일괄 추출: 플레이 모드 한 번으로 장면 목록을 차례로 불러와 장면마다 플레이어를 여러 위치에 배치한 뒤 추출
// 정상 화면만 만들도록 착지·생존·지형 비겹침일 때만 추출. 결과 요약은 <출력 루트>/batch.json
using System.Collections.Generic;
using System.IO;
using MoreMountains.CorgiEngine;
using MoreMountains.Tools;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace GameQa.Extract
{
    public static class CorgiBatch
    {
        const int LoadWaitFrames = 60;
        const int SettleFrames = 45;
        const int AttemptsPerFrame = 10;
        const int SpotSamples = 50;
        const int RespawnWaitFrames = 300;
        const int MaxNoSpot = 3;
        const int FadeWaitFrames = 120;
        const int CameraWaitFrames = 120;

        [System.Serializable] class Entry { public string scene, folder, result; public float x, y; }
        [System.Serializable] class Summary { public List<Entry> frames = new List<Entry>(); public string status; }

        static Queue<string> pending;
        static string currentScene;
        static IEnumerator<object> job;
        static System.Func<string, IEnumerator<object>> sceneJob;
        static Summary summary;
        static string root;
        static int? savedLives;

        /// <summary>진행 상황 (MCP 등에서 확인)</summary>
        public static string Status { get; private set; } = "idle";

        /// <param name="scenes">장면 에셋 경로</param>
        /// <param name="framesPerScene">장면마다 추출할 프레임 수</param>
        /// <param name="attachHealthBars">체력바 없는 적에 MMHealthBar를 실행 중 부착 (씬 파일은 그대로)</param>
        /// <param name="inject">정상 프레임마다 버그 주입 프레임도 추출 (CorgiInject)</param>
        public static void Start(string[] scenes, string outRoot, int framesPerScene, int seed = 0, bool attachHealthBars = true, string game = "corgi", bool inject = false)
        {
            if (!EditorApplication.isPlaying) throw new System.InvalidOperationException("플레이 모드에서 실행");
            if (pending != null) throw new System.InvalidOperationException("실행 중: " + Status);
            root = outRoot;
            Directory.CreateDirectory(root);
            summary = new Summary();
            pending = new Queue<string>(scenes);
            sceneJob = path => RunScene(path, framesPerScene, seed, attachHealthBars, game, inject).GetEnumerator();
            job = null;
            EditorApplication.update += Step;
            Status = "started";
        }

        [System.Serializable] class Config { public string game; public int frames_per_scene, seed; public string[] train, eval; }

        /// <summary>장면 목록 파일(data/screens/corgi_engine.json)의 분할 하나를 추출. split: train 또는 eval. inject: 버그 주입 프레임도 추출</summary>
        public static void StartFromConfig(string configPath, string split, string outRoot, bool inject = false)
        {
            var c = JsonUtility.FromJson<Config>(File.ReadAllText(configPath));
            var scenes = split == "train" ? c.train : split == "eval" ? c.eval : throw new System.ArgumentException("split: train 또는 eval");
            Start(scenes, outRoot, c.frames_per_scene, c.seed, true, c.game, inject);
        }

        public static void Stop() => Finish("stopped");

        /// <summary>장면 하나씩 진행. 장면에서 예외가 나면 기록하고 다음 장면으로</summary>
        static void Step()
        {
            if (!EditorApplication.isPlaying) { Finish("stopped: 플레이 모드 종료"); return; }
            try
            {
                if (job != null && job.MoveNext()) return;
            }
            catch (System.Exception e)
            {
                summary.frames.Add(new Entry { scene = currentScene, result = "skipped: 오류 " + e.Message });
                Debug.LogException(e);
            }
            if (pending.Count == 0) { Finish($"done: {summary.frames.FindAll(f => f.result.StartsWith("ok")).Count} frames"); return; }
            var path = pending.Dequeue();
            currentScene = Path.GetFileNameWithoutExtension(path);
            job = sceneJob(path);
        }

        static void Finish(string status)
        {
            EditorApplication.update -= Step;
            job = null;
            pending = null;
            if (savedLives.HasValue && GameManager.Instance != null) GameManager.Instance.MaximumLives = savedLives.Value;
            savedLives = null;
            Status = status;
            if (summary != null)
            {
                summary.status = status;
                File.WriteAllText(Path.Combine(root, "batch.json"), JsonUtility.ToJson(summary, true));
            }
        }

        static IEnumerable<object> WaitFrames(int n)
        {
            int until = Time.frameCount + n;
            while (Time.frameCount < until) yield return null;
        }

        /// <summary>일시정지(시간 정지, 일시정지 메뉴)가 남아 있으면 해제. GameManager는 장면 전환 후에도 남아 다음 장면까지 멈춤</summary>
        static void Unpause()
        {
            var gm = GameManager.Instance;
            if (gm != null && gm.Paused && LevelManager.Instance != null) gm.UnPause();
            if (Time.timeScale == 0f) MoreMountains.Feedbacks.MMTimeScaleEvent.Trigger(MoreMountains.Feedbacks.MMTimeScaleMethods.Unfreeze, 1f, 0f, false, 0f, false);
        }

        /// <summary>추출 준비: FPS 표시 끔, 체력바 없는 적에 체력바 부착</summary>
        static void Prepare(bool attachHealthBars)
        {
            foreach (var fps in Object.FindObjectsByType<MMFPSCounter>(FindObjectsSortMode.None)) fps.gameObject.SetActive(false);
            if (!attachHealthBars) return;
            foreach (var c in Object.FindObjectsByType<Character>(FindObjectsSortMode.None))
                if (c.CharacterType != Character.CharacterTypes.Player && c.GetComponent<Health>() != null && c.GetComponent<MMHealthBar>() == null)
                    AttachHealthBar(c);
        }

        /// <summary>목숨 제한이 있으면 배치 중 사망이 게임 오버 장면 전환으로 이어지므로 끔 (종료 시 복원)</summary>
        static void NoLivesLimit()
        {
            var gm = GameManager.Instance;
            if (gm == null || gm.MaximumLives <= 0) return;
            savedLives ??= gm.MaximumLives;
            gm.MaximumLives = 0;
        }

        /// <summary>캐릭터 그림 바로 위에 체력바 부착 (기본 위치는 크기가 다른 캐릭터에 맞지 않음)</summary>
        static void AttachHealthBar(Character c)
        {
            var top = float.NegativeInfinity;
            foreach (var r in c.GetComponentsInChildren<SpriteRenderer>())
                if (r.enabled && r.sprite != null && r.GetComponentInParent<Weapon>() == null) top = Mathf.Max(top, r.bounds.max.y);
            var bar = c.gameObject.AddComponent<MMHealthBar>();
            if (float.IsNegativeInfinity(top)) return;
            // MMHealthBar는 Awake(부착 즉시)에서 위치를 읽어 따라가기 컴포넌트를 만들므로, 만들어진 컴포넌트의 위치를 바꿈
            bar.HealthBarOffset = new Vector3(0f, top - c.transform.position.y + bar.Size.y, 0f);
            if (FollowField.GetValue(bar) is MMFollowTarget follow) follow.Offset = bar.HealthBarOffset;
        }

        static readonly System.Reflection.FieldInfo FollowField =
            typeof(MMHealthBar).GetField("_followTransform", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        static Character Player(LevelManager level) =>
            level != null && level.Players != null && level.Players.Count > 0 ? level.Players[0] : null;

        static IEnumerable<object> RunScene(string path, int framesPerScene, int seed, bool attachHealthBars, string game, bool inject)
        {
            var scene = Path.GetFileNameWithoutExtension(path);
            Status = $"{scene}: loading";
            Unpause();
            NoLivesLimit();
            var op = EditorSceneManager.LoadSceneAsyncInPlayMode(path, new LoadSceneParameters(LoadSceneMode.Single));
            while (!op.isDone) yield return null;
            NoLivesLimit();
            foreach (var w in WaitFrames(LoadWaitFrames)) yield return w;
            if (SceneManager.GetActiveScene().path != path)
            {
                summary.frames.Add(new Entry { scene = scene, result = "skipped: 다른 장면으로 전환됨 " + SceneManager.GetActiveScene().name });
                yield break;
            }
            var level = LevelManager.Instance;
            if (Player(level) == null)
            {
                summary.frames.Add(new Entry { scene = scene, result = "skipped: 플레이어 없음" });
                yield break;
            }
            foreach (var w in ClearFade(level)) yield return w;
            Prepare(attachHealthBars);

            var rng = new System.Random(seed ^ StableHash(scene));
            int captured = 0, noSpot = 0;
            for (int attempt = 0; captured < framesPerScene && attempt < framesPerScene * AttemptsPerFrame; attempt++)
            {
                // 사망 후 장면을 다시 불러오는 데모가 있어 시도마다 장면·레벨·플레이어를 다시 확인
                if (SceneManager.GetActiveScene().path != path)
                {
                    summary.frames.Add(new Entry { scene = scene, result = "skipped: 다른 장면으로 전환됨 " + SceneManager.GetActiveScene().name });
                    yield break;
                }
                if (level != LevelManager.Instance)
                {
                    level = LevelManager.Instance;
                    NoLivesLimit();
                    Prepare(attachHealthBars);
                }
                Unpause();
                foreach (var w in ClearFade(level)) yield return w;
                var player = Player(level);
                if (player == null) { foreach (var w in WaitFrames(SettleFrames)) yield return w; continue; }
                var controller = player.GetComponent<CorgiController>();
                var b = level.LevelBounds;
                var spot = Spot(b, controller, rng);
                if (spot == null)
                {
                    summary.frames.Add(new Entry { scene = scene, result = "skipped: 배치할 바닥 없음" });
                    if (++noSpot >= MaxNoSpot) yield break;
                    foreach (var w in WaitFrames(SettleFrames)) yield return w;
                    continue;
                }
                Status = $"{scene}: frame {captured} attempt {attempt}";
                controller.SetTransformPosition(spot.Value);
                controller.AnchorToGround();
                controller.SetForce(Vector2.zero);
                foreach (var w in WaitFrames(SettleFrames)) yield return w;
                // 카메라가 천천히 따라오는 데모가 있어 카메라가 멈출 때까지 대기
                for (int i = 0; i < CameraWaitFrames && Camera.main != null; i++)
                {
                    var before = Camera.main.transform.position;
                    yield return null;
                    if (Camera.main == null || (Camera.main.transform.position - before).sqrMagnitude < 1e-6f) break;
                }

                if (player == null || Player(level) != player)
                {
                    summary.frames.Add(new Entry { scene = scene, result = "skipped: 플레이어 교체" });
                    continue;
                }
                var entry = new Entry { scene = scene, x = player.transform.position.x, y = player.transform.position.y };
                var reason = Invalid(player, controller, b);
                if (reason != null)
                {
                    entry.result = "skipped: " + reason;
                    summary.frames.Add(entry);
                    // 사망 등은 리스폰될 때까지 기다린 뒤 다음 시도
                    for (int w = 0; w < RespawnWaitFrames && (player != null && player.ConditionState.CurrentState != CharacterStates.CharacterConditions.Normal); w++) yield return null;
                    continue;
                }
                entry.folder = $"{game}_{scene}_{captured:00}";
                entry.result = "ok: " + CorgiCapture.Run(Path.Combine(root, entry.folder));
                summary.frames.Add(entry);
                if (inject)
                    foreach (var (folder, result) in CorgiInject.Run(root, entry.folder))
                        summary.frames.Add(new Entry { scene = scene, folder = folder, result = result, x = entry.x, y = entry.y });
                captured++;
            }
        }

        /// <summary>정상 화면이 아니면 이유. 착지, 생존, 고체 지형과 비겹침 (일방 발판은 통과 중일 수 있어 제외)</summary>
        static string Invalid(Character player, CorgiController controller, Bounds bounds)
        {
            if (player.ConditionState.CurrentState != CharacterStates.CharacterConditions.Normal) return "상태 " + player.ConditionState.CurrentState;
            if (!controller.State.IsGrounded) return "공중";
            if (!bounds.Contains(new Vector3(player.transform.position.x, player.transform.position.y, bounds.center.z))) return "레벨 경계 밖";
            if (Fading()) return "화면 전체 효과 중";
            if (Time.timeScale == 0f || (GameManager.Instance != null && GameManager.Instance.Paused)) return "일시정지 중";
            var view = Camera.main != null ? Camera.main.WorldToViewportPoint(controller.ColliderCenterPosition) : Vector3.zero;
            if (view.x < 0f || view.x > 1f || view.y < 0f || view.y > 1f) return "플레이어가 화면 밖";
            int solidOnly = controller.PlatformMask & ~CorgiMapping.OneWayMask(controller);
            if (Physics2D.OverlapBox(controller.ColliderCenterPosition, controller.ColliderSize * 0.9f, 0f, solidOnly) != null) return "지형과 겹침";
            return null;
        }

        /// <summary>배치 위치: 레벨 경계 안 무작위 지점에서 아래로 찾은 바닥 바로 위. 플레이어가 들어갈 빈 공간이어야 함</summary>
        static Vector2? Spot(Bounds b, CorgiController controller, System.Random rng)
        {
            for (int i = 0; i < SpotSamples; i++)
            {
                var origin = new Vector2(Mathf.Lerp(b.min.x, b.max.x, (float)rng.NextDouble()), Mathf.Lerp(b.min.y, b.max.y, (float)rng.NextDouble()));
                var hit = Physics2D.Raycast(origin, Vector2.down, b.size.y, controller.PlatformMask);
                if (hit.collider == null || hit.distance <= 0f) continue;
                var p = hit.point + Vector2.up * (controller.ColliderSize.y / 2f - controller.ColliderOffset.y + 0.05f);
                if (Physics2D.OverlapBox(p + controller.ColliderOffset, controller.ColliderSize, 0f, controller.PlatformMask) == null) return p;
            }
            return null;
        }

        /// <summary>화면 전체 효과(페이드, 피격 섬광)가 보이는 중. 화면 전체를 덮어 월드 라벨이 지워지므로 제외</summary>
        /// <summary>페이드가 보이면 기다림. 실행 중 장면 전환에서는 레벨 시작 페이드가 걸리지 않고 남는 경우가 있어
        /// 레벨 시작 페이드를 다시 보내고, 그래도 남으면 페이드가 끝난 상태(정상 플레이의 레벨 시작 직후)로 맞춤</summary>
        static IEnumerable<object> ClearFade(LevelManager level)
        {
            for (int i = 0; i < FadeWaitFrames && Fading(); i++) yield return null;
            if (!Fading() || level == null) yield break;
            var player = Player(level);
            MMFadeOutEvent.Trigger(level.IntroFadeDuration, level.FadeTween, level.FaderID, false, player != null ? player.transform.position : Vector3.zero);
            foreach (var w in WaitFrames(LoadWaitFrames)) yield return w;
            if (Fading())
                foreach (var f in Faders())
                    foreach (var cg in f.GetComponentsInChildren<CanvasGroup>()) cg.alpha = 0f;
        }

        static List<Component> Faders()
        {
            var faders = new List<Component>();
            faders.AddRange(Object.FindObjectsByType<MMFader>(FindObjectsSortMode.None));
            faders.AddRange(Object.FindObjectsByType<MMFaderRound>(FindObjectsSortMode.None));
            faders.AddRange(Object.FindObjectsByType<MMFaderDirectional>(FindObjectsSortMode.None));
            return faders;
        }

        static bool Fading()
        {
            var faders = Faders();
            faders.AddRange(Object.FindObjectsByType<MoreMountains.Feedbacks.MMFlash>(FindObjectsSortMode.None));
            foreach (var f in faders)
                foreach (var g in f.GetComponentsInChildren<UnityEngine.UI.Graphic>())
                    if (g.enabled && g.color.a * g.canvasRenderer.GetInheritedAlpha() >= 0.05f) return true;
            return false;
        }

        /// <summary>실행 환경과 무관한 문자열 해시 (FNV-1a)</summary>
        static int StableHash(string s)
        {
            unchecked
            {
                uint h = 2166136261;
                foreach (var ch in s) { h ^= ch; h *= 16777619; }
                return (int)h;
            }
        }
    }
}
