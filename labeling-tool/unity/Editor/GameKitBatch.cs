// Unity 2D Game Kit 일괄 추출: 플레이 모드 한 번으로 장면 목록을 차례로 불러와 장면마다 플레이어를 여러 위치에 배치한 뒤 추출
// 정상 화면만 만들도록 착지·지형 비겹침·화면 전체 효과 없음일 때만 추출. 결과 요약은 <출력 루트>/batch.json
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Gamekit2D;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace GameQa.Extract
{
    public static class GameKitBatch
    {
        const int LoadWaitFrames = 90;
        const int SettleFrames = 45;
        const int AttemptsPerFrame = 10;
        const int SpotSamples = 50;
        const int CameraWaitFrames = 180;
        const int FadeWaitFrames = 180;
        const float MovedTolerance = 1f;

        [System.Serializable] class Entry { public string scene, folder, result; public float x, y; }
        [System.Serializable] class Summary { public List<Entry> frames = new List<Entry>(); public string status; }
        [System.Serializable] class Config { public string game; public int frames_per_scene, seed; public string[] eval; }

        static Queue<string> pending;
        static string currentScene;
        static IEnumerator<object> job;
        static System.Func<string, IEnumerator<object>> sceneJob;
        static Summary summary;
        static string root;

        /// <summary>진행 상황 (MCP 등에서 확인)</summary>
        public static string Status { get; private set; } = "idle";

        /// <param name="scenes">장면 에셋 경로</param>
        /// <param name="framesPerScene">장면마다 추출할 프레임 수</param>
        /// <param name="inject">정상 프레임마다 버그 주입 프레임도 추출 (GameKitInject)</param>
        public static void Start(string[] scenes, string outRoot, int framesPerScene, int seed = 0, string game = "gamekit", bool inject = false)
        {
            if (!EditorApplication.isPlaying) throw new System.InvalidOperationException("플레이 모드에서 실행");
            if (pending != null) throw new System.InvalidOperationException("실행 중: " + Status);
            root = outRoot;
            Directory.CreateDirectory(root);
            summary = new Summary();
            pending = new Queue<string>(scenes);
            sceneJob = path => RunScene(path, framesPerScene, seed, game, inject).GetEnumerator();
            job = null;
            EditorApplication.update += Step;
            Status = "started";
        }

        /// <summary>장면 목록 파일(data/screens/gamekit_engine.json)의 평가 분할을 추출. inject: 버그 주입 프레임도 추출</summary>
        public static void StartFromConfig(string configPath, string outRoot, bool inject = false)
        {
            var c = JsonUtility.FromJson<Config>(File.ReadAllText(configPath));
            Start(c.eval, outRoot, c.frames_per_scene, c.seed, c.game, inject);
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

        static Camera WorldCamera() => Object.FindObjectsByType<Camera>(FindObjectsSortMode.None).FirstOrDefault(c => c.enabled && c.name != "GameQaUiCamera");

        /// <summary>레벨 범위: 플레이어가 서는 충돌체 전체의 경계</summary>
        static Bounds? LevelBounds(int solid)
        {
            Bounds? b = null;
            foreach (var c in Object.FindObjectsByType<Collider2D>(FindObjectsSortMode.None))
            {
                if (c.isTrigger || (solid & (1 << c.gameObject.layer)) == 0) continue;
                if (b == null) b = c.bounds;
                else { var x = b.Value; x.Encapsulate(c.bounds); b = x; }
            }
            return b;
        }

        static IEnumerable<object> RunScene(string path, int framesPerScene, int seed, string game, bool inject)
        {
            var scene = Path.GetFileNameWithoutExtension(path);
            Status = $"{scene}: loading";
            Time.timeScale = 1f;
            var op = EditorSceneManager.LoadSceneAsyncInPlayMode(path, new LoadSceneParameters(LoadSceneMode.Single));
            while (!op.isDone) yield return null;
            foreach (var w in WaitFrames(LoadWaitFrames)) yield return w;
            for (int i = 0; i < FadeWaitFrames && ScreenFader.IsFading; i++) yield return null;
            if (SceneManager.GetActiveScene().path != path)
            {
                summary.frames.Add(new Entry { scene = scene, result = "skipped: 다른 장면으로 전환됨 " + SceneManager.GetActiveScene().name });
                yield break;
            }

            var rng = new System.Random(seed ^ StableHash(scene));
            int captured = 0;
            for (int attempt = 0; captured < framesPerScene && attempt < framesPerScene * AttemptsPerFrame; attempt++)
            {
                if (SceneManager.GetActiveScene().path != path)
                {
                    summary.frames.Add(new Entry { scene = scene, result = "skipped: 다른 장면으로 전환됨 " + SceneManager.GetActiveScene().name });
                    yield break;
                }
                var player = PlayerCharacter.PlayerInstance;
                if (player == null) { foreach (var w in WaitFrames(SettleFrames)) yield return w; continue; }
                var controller = player.GetComponent<CharacterController2D>();
                var capsule = player.GetComponent<CapsuleCollider2D>();
                // 배치 중 피해로 생기는 깜빡임·넉백을 막음 (함정의 강제 리스폰은 위치 변화로 걸러짐)
                player.damageable.EnableInvulnerability(true);
                var bounds = LevelBounds(controller.groundedLayerMask);
                var spot = bounds == null ? null : GameKitMapping.WithFilledColliders(() => Spot(bounds.Value, controller, capsule, rng));
                if (spot == null)
                {
                    summary.frames.Add(new Entry { scene = scene, result = "skipped: 배치할 바닥 없음" });
                    yield break;
                }
                Status = $"{scene}: frame {captured} attempt {attempt}";
                // CharacterController2D.Teleport만으로는 위치가 바뀌지 않음 (MovePosition이 다음 물리 갱신에서 덮임). 강체·Transform을 함께 옮김
                controller.Rigidbody2D.position = spot.Value;
                controller.Rigidbody2D.linearVelocity = Vector2.zero;
                player.transform.position = spot.Value;
                controller.Teleport(spot.Value);
                foreach (var w in WaitFrames(SettleFrames)) yield return w;
                // 카메라가 따라오는 동안 대기 (Cinemachine 감쇠)
                for (int i = 0; i < CameraWaitFrames; i++)
                {
                    var cam = WorldCamera();
                    if (cam == null) break;
                    var before = cam.transform.position;
                    yield return null;
                    if ((cam.transform.position - before).sqrMagnitude < 1e-6f) break;
                }
                for (int i = 0; i < FadeWaitFrames && ScreenFader.IsFading; i++) yield return null;
                if (PlayerCharacter.PlayerInstance != player) { summary.frames.Add(new Entry { scene = scene, result = "skipped: 플레이어 교체" }); continue; }

                var entry = new Entry { scene = scene, x = player.transform.position.x, y = player.transform.position.y };
                var reason = Invalid(player, controller, capsule, spot.Value);
                if (reason != null)
                {
                    entry.result = "skipped: " + reason;
                    summary.frames.Add(entry);
                    continue;
                }
                entry.folder = $"{game}_{scene}_{captured:00}";
                entry.result = "ok: " + GameKitCapture.Run(Path.Combine(root, entry.folder));
                summary.frames.Add(entry);
                if (inject)
                    foreach (var (folder, result) in GameKitInject.Run(root, entry.folder))
                        summary.frames.Add(new Entry { scene = scene, folder = folder, result = result, x = entry.x, y = entry.y });
                captured++;
            }
        }

        /// <summary>정상 화면이 아니면 이유. 착지, 배치 위치 유지(함정 리스폰·장면 이동 없음), 고체 지형과 비겹침, 화면 전체 효과 없음</summary>
        static string Invalid(PlayerCharacter player, CharacterController2D controller, CapsuleCollider2D capsule, Vector2 spot)
        {
            if (player.damageable.CurrentHealth <= 0) return "사망";
            if (!controller.IsGrounded) return "공중";
            if (Vector2.Distance(player.transform.position, spot) > MovedTolerance) return "배치 위치에서 이동";
            if (ScreenFader.IsFading || Faded()) return "화면 전체 효과 중";
            if (Time.timeScale == 0f) return "일시정지 중";
            var cam = WorldCamera();
            var view = cam != null ? cam.WorldToViewportPoint(capsule.bounds.center) : Vector3.zero;
            if (view.x < 0f || view.x > 1f || view.y < 0f || view.y > 1f) return "플레이어가 화면 밖";
            // 일방 발판은 통과 중일 수 있어 제외
            if (GameKitMapping.WithFilledColliders(() => Physics2D.OverlapBoxAll(capsule.bounds.center, capsule.bounds.size * 0.9f, 0f, controller.groundedLayerMask)
                    .Any(c => !c.isTrigger && !GameKitMapping.OneWay(c)))) return "지형과 겹침";
            return null;
        }

        /// <summary>페이드·게임 오버 화면이 남아 있음</summary>
        static bool Faded()
        {
            var f = ScreenFader.Instance;
            if (f == null) return false;
            return new[] { f.faderCanvasGroup, f.loadingCanvasGroup, f.gameOverCanvasGroup }.Any(g => g != null && g.gameObject.activeInHierarchy && g.alpha >= 0.05f);
        }

        /// <summary>배치 위치: 레벨 범위 안 무작위 지점에서 아래로 찾은 바닥 바로 위. 플레이어가 들어갈 빈 공간이어야 함.
        /// 충돌체를 채운 상태에서 호출 (지형 안쪽에서 시작한 레이는 거리 0으로 걸러짐)</summary>
        static Vector2? Spot(Bounds b, CharacterController2D controller, CapsuleCollider2D capsule, System.Random rng)
        {
            var size = capsule.bounds.size;
            var offset = (Vector2)(capsule.bounds.center - controller.transform.position);
            for (int i = 0; i < SpotSamples; i++)
            {
                var origin = new Vector2(Mathf.Lerp(b.min.x, b.max.x, (float)rng.NextDouble()), Mathf.Lerp(b.min.y, b.max.y, (float)rng.NextDouble()));
                var hit = Physics2D.Raycast(origin, Vector2.down, b.size.y, controller.groundedLayerMask);
                if (hit.collider == null || hit.distance <= 0f || hit.collider.isTrigger) continue;
                var p = hit.point + Vector2.up * (size.y / 2f - offset.y + 0.05f);
                if (Physics2D.OverlapBox(p + offset, size, 0f, controller.groundedLayerMask) != null) continue;
                // 장면 전환 지점 안에는 두지 않음
                if (Physics2D.OverlapBoxAll(p + offset, size, 0f).Any(c => c.GetComponent<TransitionPoint>() != null)) continue;
                return p;
            }
            return null;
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
