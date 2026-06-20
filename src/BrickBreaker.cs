using UnityEngine;

using System.Collections.Generic;

// ブロック崩し (Brick Breaker) — コードからシーンを丸ごと構築する。
// .unity を手編集せず、RuntimeInitializeOnLoadMethod で自動生成する方針（AutoShot と共存）。
// Step 1: 正射影カメラ・左右/上の壁・下のパドルを生成し、左右移動できるようにする。HUDに SCORE/BEST/LIVES。
// Step 2: ボールを Space で発射し、壁とパドルで反射させる。
// Step 3: ブロックのグリッドを生成。ボールが当たったら破壊＋反射＋加点。
// Step 4: 残機制＋ゲームオーバー＋クリア（全破壊で次ステージ）＋R リスタート。
// Step 5: 難易度上昇＋見た目の調整 → 完成判定。
public class BrickBreaker : MonoBehaviour
{
    // プレイフィールドの大きさ（カメラ orthographicSize と 16:9 を基準に算出）。
    public const float OrthoSize = 6f;                       // 縦半分の見える範囲
    public const float HalfWidth = OrthoSize * (16f / 9f);   // 横半分 ≒ 10.67

    public const float WallThick = 0.5f;                     // 壁の厚み
    // プレイ可能領域（壁の内側）の半幅。ボール／パドルはこの内側で動く。
    public static float PlayHalfW => HalfWidth - WallThick;

    public const float PaddleY = -5.0f;                      // パドルの高さ
    public const float PaddleW = 2.4f;                       // パドルの横幅
    public const float PaddleH = 0.5f;                       // パドルの厚み
    public const float PaddleSpeed = 14f;                    // 横移動速度

    public const float BallSize = 0.4f;                      // ボール直径
    public const float BallRadius = BallSize * 0.5f;
    public const float BallSpeed = 9f;                       // ボールの基準速度（STAGE1）
    public const float SpeedPerStage = 0.9f;                 // ステージごとの加速量
    public const float MaxBallSpeed = 16f;                   // 速度の上限

    // ブロックのグリッド。プレイ幅いっぱいに並べ、ボールが当たったら破壊する。
    public const int BrickRows = 5;
    public const int BrickCols = 9;
    public const float BrickTopY = OrthoSize - 2.4f;         // 最上段ブロックの中心Y（上にHUD帯を確保）
    public const float BrickRowH = 0.72f;                    // 行ピッチ（セルの高さ）
    public const float BrickGap = 0.16f;                     // ブロック間の隙間

    // ブロック1個ぶんの中心と半サイズ（AABB 当たり判定用）。
    struct Brick { public Transform t; public float cx, cy, hw, hh; }
    readonly List<Brick> bricks = new List<Brick>();

    Transform paddle;

    Transform ball;
    Vector2 ballVel;       // ボールの速度ベクトル
    bool ballStuck = true; // パドル上で待機中（Space で発射）

    int score;
    int best;
    int lives = 3;
    int stage = 1;        // 現在のステージ（全破壊でインクリメント）
    int combo;            // 連続ヒット数（パドルに当たる/ミスでリセット）
    int maxCombo;         // セッション最大コンボ
    float ballSpeed = BallSpeed; // 現ステージのボール速度（ステージで加速）
    bool gameOver;        // ゲームオーバー中（操作停止、Rで再開）
    Renderer ballRenderer; // ボールの色を速度で「加熱」させる
    TextMesh scoreLabel;  // ワールド空間のHUD（カメラ描画＝スクショに写る）
    TextMesh centerLabel; // 中央メッセージ（GAME OVER / CLEAR。通常は非表示）

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        var go = new GameObject("__BrickBreaker");
        go.AddComponent<BrickBreaker>();
        DontDestroyOnLoad(go);
    }

    void Awake()
    {
        BuildScene();
    }

    void BuildScene()
    {
        // テスト用の置物（"Cube"）が残っていれば撤去してビューをきれいにする。
        var stray = GameObject.Find("Cube");
        if (stray != null) Destroy(stray);

        // --- カメラ：正面・正射影で XY 平面を見る ---
        var cam = Camera.main;
        if (cam == null)
        {
            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            cam = camGo.AddComponent<Camera>();
        }
        cam.orthographic = true;
        cam.orthographicSize = OrthoSize;
        cam.transform.position = new Vector3(0f, 0f, -10f);
        cam.transform.rotation = Quaternion.identity;
        cam.backgroundColor = new Color(0.05f, 0.06f, 0.10f); // 深い紺
        cam.clearFlags = CameraClearFlags.SolidColor;

        // --- 壁（左・右・上）。内側でボールとパドルが動く ---
        var wallCol = new Color(0.28f, 0.30f, 0.42f);
        MakeWall("WallLeft", new Vector3(-HalfWidth + WallThick * 0.5f, 0f, 0f), new Vector3(WallThick, OrthoSize * 2f, 1f), wallCol);
        MakeWall("WallRight", new Vector3(HalfWidth - WallThick * 0.5f, 0f, 0f), new Vector3(WallThick, OrthoSize * 2f, 1f), wallCol);
        MakeWall("WallTop", new Vector3(0f, OrthoSize - WallThick * 0.5f, 0f), new Vector3(HalfWidth * 2f, WallThick, 1f), wallCol);

        // --- パドル（横長の水色プレート） ---
        var p = GameObject.CreatePrimitive(PrimitiveType.Cube);
        p.name = "Paddle";
        p.transform.position = new Vector3(0f, PaddleY, 0f);
        p.transform.localScale = new Vector3(PaddleW, PaddleH, 1f);
        Paint(p, new Color(0.35f, 0.78f, 1f));
        paddle = p.transform;

        // --- ボール（白い球。最初はパドル上で待機） ---
        var b = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        b.name = "Ball";
        b.transform.localScale = Vector3.one * BallSize;
        Paint(b, new Color(1f, 0.95f, 0.7f));
        ball = b.transform;
        ballRenderer = b.GetComponent<Renderer>();
        SetStageSpeed();
        StickBallToPaddle();

        // --- ブロックのグリッド ---
        BuildBricks();

        // --- スコアHUD（ワールド空間テキスト。上部のHUD帯に小さめで配置） ---
        scoreLabel = MakeText("ScoreHUD", new Vector3(-HalfWidth + 0.7f, OrthoSize - 0.55f, 0f), TextAnchor.UpperLeft);
        scoreLabel.transform.localScale = Vector3.one * 0.12f; // ブロックに被らないよう少し小さく
        UpdateScoreLabel();

        // --- 中央メッセージ（最初は隠す） ---
        centerLabel = MakeText("CenterHUD", new Vector3(0f, 0.5f, 0f), TextAnchor.MiddleCenter);
        centerLabel.color = new Color(1f, 0.85f, 0.4f);
        centerLabel.gameObject.SetActive(false);
    }

    // ブロックをグリッド状に生成。行ごとに色を変えて見やすくする。
    void BuildBricks()
    {
        bricks.Clear();
        float fullW = 2f * PlayHalfW;
        float cellW = fullW / BrickCols;
        float brickW = cellW - BrickGap;
        float brickH = BrickRowH - BrickGap;
        Color[] rowColors =
        {
            new Color(0.95f, 0.35f, 0.35f), // 赤
            new Color(0.96f, 0.62f, 0.30f), // 橙
            new Color(0.95f, 0.88f, 0.35f), // 黄
            new Color(0.45f, 0.85f, 0.45f), // 緑
            new Color(0.45f, 0.70f, 0.95f), // 青
        };
        for (int r = 0; r < BrickRows; r++)
        {
            float y = BrickTopY - r * BrickRowH;
            Color c = rowColors[r % rowColors.Length];
            for (int col = 0; col < BrickCols; col++)
            {
                float x = -PlayHalfW + cellW * (col + 0.5f);
                var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.name = "Brick";
                go.transform.position = new Vector3(x, y, 0f);
                go.transform.localScale = new Vector3(brickW, brickH, 1f);
                Paint(go, c);
                bricks.Add(new Brick { t = go.transform, cx = x, cy = y, hw = brickW * 0.5f, hh = brickH * 0.5f });
            }
        }
    }

    void MakeWall(string name, Vector3 pos, Vector3 scale, Color c)
    {
        var w = GameObject.CreatePrimitive(PrimitiveType.Cube);
        w.name = name;
        w.transform.position = pos;
        w.transform.localScale = scale;
        Paint(w, c);
    }

    // ワールド空間の TextMesh を生成。ortho カメラに写るのでスクショに残る。
    TextMesh MakeText(string name, Vector3 pos, TextAnchor anchor)
    {
        var go = new GameObject(name);
        go.transform.position = pos;
        go.transform.localScale = Vector3.one * 0.18f;
        var tm = go.AddComponent<TextMesh>();
        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (font == null) font = Resources.GetBuiltinResource<Font>("Arial.ttf");
        tm.font = font;
        tm.GetComponent<MeshRenderer>().sharedMaterial = font.material;
        tm.fontSize = 64;
        tm.characterSize = 1f;
        tm.anchor = anchor;
        tm.color = Color.white;
        return tm;
    }

    void UpdateScoreLabel()
    {
        if (scoreLabel == null) return;
        string comboLine = combo >= 2 ? string.Format("\nCOMBO x{0}", combo) : "";
        scoreLabel.text = string.Format("SCORE {0}\nBEST {1}   LIVES {2}   STAGE {3}{4}", score, best, lives, stage, comboLine);
    }

    // ステージに応じてボール速度を設定し、速いほど色を「加熱」させる（黄→赤）。
    void SetStageSpeed()
    {
        ballSpeed = Mathf.Min(BallSpeed + (stage - 1) * SpeedPerStage, MaxBallSpeed);
        if (ballRenderer != null)
        {
            float heat = Mathf.InverseLerp(BallSpeed, MaxBallSpeed, ballSpeed); // 0..1
            Color cool = new Color(1f, 0.95f, 0.7f);  // ぬるい黄
            Color hot = new Color(1f, 0.45f, 0.30f);  // 熱い橙赤
            var c = Color.Lerp(cool, hot, heat);
            var m = ballRenderer.material;
            m.color = c;
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        }
    }

    // コンボに応じた加点（連続ヒットで伸びる）。1-3→+1, 4-6→+2 …
    void AddBrickScore()
    {
        combo += 1;
        if (combo > maxCombo) maxCombo = combo;
        int gain = 1 + (combo - 1) / 3;
        score += gain;
        if (score > best) best = score;
    }

    void ResetCombo()
    {
        combo = 0;
    }

    void ShowCenter(string msg)
    {
        if (centerLabel == null) return;
        centerLabel.text = msg;
        centerLabel.gameObject.SetActive(true);
    }

    void HideCenter()
    {
        if (centerLabel != null) centerLabel.gameObject.SetActive(false);
    }

    // ボールを落としたとき：残機を減らし、0 ならゲームオーバー、残っていれば発射待ちに戻す。
    void LoseLife()
    {
        lives -= 1;
        ResetCombo();
        UpdateScoreLabel();
        if (lives <= 0)
        {
            gameOver = true;
            ShowCenter(string.Format("GAME OVER\nSCORE {0}  STAGE {1}  MAXCOMBO x{2}\nPress R", score, stage, maxCombo));
        }
        else
        {
            StickBallToPaddle();
        }
    }

    // 全ブロック破壊：次ステージへ。ブロックを並べ直し、発射待ちに戻す。
    void NextStage()
    {
        stage += 1;
        ResetCombo();
        SetStageSpeed();
        BuildBricks();
        StickBallToPaddle();
        UpdateScoreLabel();
        ShowCenter(string.Format("STAGE {0}\nSPEED UP!  Press SPACE", stage));
    }

    // R で最初から再開（スコア・残機・ステージ・ブロックを初期化）。
    void Restart()
    {
        score = 0;
        lives = 3;
        stage = 1;
        combo = 0;
        maxCombo = 0;
        gameOver = false;
        SetStageSpeed();
        foreach (var bk in bricks) if (bk.t != null) Destroy(bk.t.gameObject);
        BuildBricks();
        StickBallToPaddle();
        HideCenter();
        UpdateScoreLabel();
    }

    void Update()
    {
        if (paddle == null) return;

        if (Input.GetKeyDown(KeyCode.R)) { Restart(); return; }
        if (gameOver) return;

        float dir = 0f;
        if (Input.GetKey(KeyCode.LeftArrow) || Input.GetKey(KeyCode.A)) dir -= 1f;
        if (Input.GetKey(KeyCode.RightArrow) || Input.GetKey(KeyCode.D)) dir += 1f;

        var pos = paddle.position;
        pos.x += dir * PaddleSpeed * Time.deltaTime;
        float limit = PlayHalfW - PaddleW * 0.5f; // パドルの半幅ぶん壁の内側でクランプ
        pos.x = Mathf.Clamp(pos.x, -limit, limit);
        paddle.position = pos;

        UpdateBall();
    }

    // ボールをパドル中央のすぐ上に乗せ、発射待ち状態にする。
    void StickBallToPaddle()
    {
        if (ball == null || paddle == null) return;
        ballStuck = true;
        ballVel = Vector2.zero;
        var bp = paddle.position;
        bp.y = PaddleY + PaddleH * 0.5f + BallRadius;
        bp.z = 0f;
        ball.position = bp;
    }

    void UpdateBall()
    {
        if (ball == null) return;

        // 待機中：パドルに追従し、Space で上方向へ発射。
        if (ballStuck)
        {
            var bp = ball.position;
            bp.x = paddle.position.x;
            ball.position = bp;
            if (Input.GetKeyDown(KeyCode.Space))
            {
                ballStuck = false;
                ballVel = new Vector2(0.35f, 1f).normalized * ballSpeed; // やや右上へ
                HideCenter();
            }
            return;
        }

        // 移動。
        Vector3 p = ball.position;
        p.x += ballVel.x * Time.deltaTime;
        p.y += ballVel.y * Time.deltaTime;

        // 左右の壁で反射。
        float xLimit = PlayHalfW - BallRadius;
        if (p.x < -xLimit) { p.x = -xLimit; ballVel.x = Mathf.Abs(ballVel.x); }
        else if (p.x > xLimit) { p.x = xLimit; ballVel.x = -Mathf.Abs(ballVel.x); }

        // 上の壁で反射。
        float yTop = OrthoSize - WallThick - BallRadius;
        if (p.y > yTop) { p.y = yTop; ballVel.y = -Mathf.Abs(ballVel.y); }

        // ブロックとの当たり判定（AABB）。当たったら破壊＋加点＋反射（1フレーム1個）。
        for (int i = 0; i < bricks.Count; i++)
        {
            var bk = bricks[i];
            if (bk.t == null) continue;
            if (Mathf.Abs(p.x - bk.cx) <= bk.hw + BallRadius && Mathf.Abs(p.y - bk.cy) <= bk.hh + BallRadius)
            {
                // 貫入量の小さい軸で反射（横から当たれば x、上下なら y を反転）。
                float overlapX = (bk.hw + BallRadius) - Mathf.Abs(p.x - bk.cx);
                float overlapY = (bk.hh + BallRadius) - Mathf.Abs(p.y - bk.cy);
                if (overlapX < overlapY)
                    ballVel.x = (p.x < bk.cx) ? -Mathf.Abs(ballVel.x) : Mathf.Abs(ballVel.x);
                else
                    ballVel.y = (p.y < bk.cy) ? -Mathf.Abs(ballVel.y) : Mathf.Abs(ballVel.y);

                Destroy(bk.t.gameObject);
                bricks.RemoveAt(i);
                AddBrickScore();
                UpdateScoreLabel();

                // 全ブロックを崩したらクリア → 次ステージへ。
                if (bricks.Count == 0)
                {
                    ball.position = p;
                    NextStage();
                    return;
                }
                break;
            }
        }

        // パドルで反射（下降中・パドル上面付近・x が桁内）。当たった位置で反射角を変える。
        float paddleTop = PaddleY + PaddleH * 0.5f + BallRadius;
        if (ballVel.y < 0f && p.y <= paddleTop && p.y > PaddleY)
        {
            float half = PaddleW * 0.5f + BallRadius;
            if (Mathf.Abs(p.x - paddle.position.x) <= half)
            {
                p.y = paddleTop;
                float off = Mathf.Clamp((p.x - paddle.position.x) / half, -1f, 1f);
                var dir = new Vector2(off, 1f).normalized; // 端ほど横へ
                ballVel = dir * ballSpeed;
                ResetCombo();   // パドルに当たったらコンボ途切れ
                UpdateScoreLabel();
            }
        }

        // 下端に落ちたらミス：残機を1減らし、0 ならゲームオーバー。
        if (p.y < PaddleY - 1.5f)
        {
            ball.position = p;
            LoseLife();
            return;
        }

        ball.position = p;
    }

    static void Paint(GameObject go, Color c)
    {
        var r = go.GetComponent<Renderer>();
        if (r == null) return;
        // URP/Built-in どちらでも壊れない単純な不透明マテリアル。
        var shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null) shader = Shader.Find("Standard");
        var m = new Material(shader);
        m.color = c;
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        r.material = m;
    }
}
