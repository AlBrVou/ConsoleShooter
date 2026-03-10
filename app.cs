using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

string[] framesRaw =
{
@"
  o
 /|\
 / \
",
@"
 \o/
  |
 / \
",
@"
  o/
 /|
 / \
",
@"
 \o
  |\
 / \
"
};

// crouch frame (shield up). First row blank to look crouched.
string crouchRaw = @"
    
 o]
/_\
";

var frames = framesRaw
    .Select(ParseFrame)
    .ToArray();

var crouch1Frame = ParseFrame(crouchRaw);
var crouch2Frame = crouch1Frame.Select(MirrorLine).ToArray();

var frames2 = frames
    .Select(f => f.Select(MirrorLine).ToArray())
    .ToArray();

int frameHeight = new[]
{
    frames.Max(f => f.Length),
    crouch1Frame.Length,
    crouch2Frame.Length
}.Max();

int frameWidth = new[]
{
    frames.Max(f => f.Max(line => line.Length)),
    crouch1Frame.Max(line => line.Length),
    crouch2Frame.Max(line => line.Length)
}.Max();

using var cts = new CancellationTokenSource();
Console.CursorVisible = false;

Console.CancelKeyPress += (s, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

// stickman 1 (WASD + F shoot)
int x1 = 0;
double y1 = Math.Max(2, Console.WindowHeight - 3 - frameHeight);
double vy1 = 0;
bool canJump1 = true;
int frameIndex1 = 0;
int lives1 = 5;
bool faceRight1 = true;

// stickman 2 (Arrows + Enter shoot)
int x2 = Math.Max(0, Console.WindowWidth - frameWidth - 1);
double y2 = Math.Max(2, Console.WindowHeight - 3 - frameHeight);
double vy2 = 0;
bool canJump2 = true;
int frameIndex2 = 2;
int lives2 = 5;
bool faceRight2 = false;

// hit flash
const int hitFlashDuration = 10;
int hitFlash1 = 0;
int hitFlash2 = 0;

// i-frames after hit
const int iFrameDuration = 18;
int iFrame1 = 0;
int iFrame2 = 0;

// input edge detection
bool prevJump1Down = false;
bool prevJump2Down = false;
bool prevShoot1Down = false;
bool prevShoot2Down = false;

// shooting
var projectiles = new List<Projectile>();
const double projectileSpeed = 1.6;
const int shootCooldownTicks = 9;
int shootCd1 = 0;
int shootCd2 = 0;

// hold to charge heavy shot
const int heavyChargeMs = 1000;
long shootHeldStart1 = 0;
long shootHeldStart2 = 0;
int pendingShot1 = 0; // 0 none, 1 small, 2 heavy
int pendingShot2 = 0; // 0 none, 1 small, 2 heavy

// shake on collision
var rng = new Random();
int shakeTimer = 0;
bool wasColliding = false;

int lastW = -1, lastH = -1;
int animTick = 0;
bool gameOver = false;
string winnerText = "";

try
{
    while (!cts.Token.IsCancellationRequested)
    {
        int w = Console.WindowWidth;
        int h = Console.WindowHeight;

        if (w != lastW || h != lastH)
        {
            Console.Clear();
            lastW = w;
            lastH = h;
        }

        if (w < frameWidth + 10 || h < frameHeight + 12)
        {
            SafeWrite(0, 0, "Resize window to continue... (Ctrl+C to exit)");
            await Task.Delay(120, cts.Token);
            continue;
        }

        int sceneTop = 2; // row 0-1 reserved for HUD
        int groundY = h - 3;
        int sceneBottom = groundY;
        int sceneH = sceneBottom - sceneTop + 1;
        int maxX = Math.Max(0, w - frameWidth);

        Platform[] platforms = BuildPlatforms(w, h);

        x1 = Math.Clamp(x1, 0, maxX);
        x2 = Math.Clamp(x2, 0, maxX);

        bool moved1 = false;
        bool moved2 = false;

        const int moveSpeed = 1;

        bool left1 = IsKeyDown(ConsoleKey.A);
        bool right1 = IsKeyDown(ConsoleKey.D);
        bool jump1Down = IsKeyDown(ConsoleKey.W);
        bool crouch1 = IsKeyDown(ConsoleKey.S);
        bool shoot1Down = IsKeyDown(ConsoleKey.F);

        bool left2 = IsKeyDown(ConsoleKey.LeftArrow);
        bool right2 = IsKeyDown(ConsoleKey.RightArrow);
        bool jump2Down = IsKeyDown(ConsoleKey.UpArrow);
        bool crouch2 = IsKeyDown(ConsoleKey.DownArrow);
        bool shoot2Down = IsKeyDown(ConsoleKey.Enter);

        int dx1 = (right1 ? 1 : 0) - (left1 ? 1 : 0);
        int dx2 = (right2 ? 1 : 0) - (left2 ? 1 : 0);

        // turning
        if (dx1 < 0) faceRight1 = false;
        else if (dx1 > 0) faceRight1 = true;

        if (dx2 < 0) faceRight2 = false;
        else if (dx2 > 0) faceRight2 = true;

        if (!crouch1 && dx1 != 0)
        {
            x1 = Math.Clamp(x1 + dx1 * moveSpeed, 0, maxX);
            moved1 = true;
        }

        if (!crouch2 && dx2 != 0)
        {
            x2 = Math.Clamp(x2 + dx2 * moveSpeed, 0, maxX);
            moved2 = true;
        }

        // jump on edge
        if (jump1Down && !prevJump1Down && canJump1)
        {
            vy1 = -1.9;
            canJump1 = false;
        }

        if (jump2Down && !prevJump2Down && canJump2)
        {
            vy2 = -1.9;
            canJump2 = false;
        }

        // shoot press/release -> queue shot
        if (shoot1Down && !prevShoot1Down) shootHeldStart1 = Environment.TickCount64;
        if (shoot2Down && !prevShoot2Down) shootHeldStart2 = Environment.TickCount64;

        // charged state while holding
        bool chargeReady1 = shoot1Down && (Environment.TickCount64 - shootHeldStart1) >= heavyChargeMs;
        bool chargeReady2 = shoot2Down && (Environment.TickCount64 - shootHeldStart2) >= heavyChargeMs;

        if (!shoot1Down && prevShoot1Down)
        {
            long held1 = Environment.TickCount64 - shootHeldStart1;
            pendingShot1 = held1 >= heavyChargeMs ? 2 : 1;
        }

        if (!shoot2Down && prevShoot2Down)
        {
            long held2 = Environment.TickCount64 - shootHeldStart2;
            pendingShot2 = held2 >= heavyChargeMs ? 2 : 1;
        }

        prevJump1Down = jump1Down;
        prevJump2Down = jump2Down;
        prevShoot1Down = shoot1Down;
        prevShoot2Down = shoot2Down;

        if (moved1 && !crouch1 && (animTick % 4 == 0))
            frameIndex1 = (frameIndex1 + 1) % frames.Length;

        if (moved2 && !crouch2 && (animTick % 4 == 0))
            frameIndex2 = (frameIndex2 + 1) % frames2.Length;

        // physics
        double prevY1 = y1;
        double prevY2 = y2;

        const double gravity = 0.18;
        vy1 += gravity;
        vy2 += gravity;

        // fast-fall while crouching in air
        if (crouch1 && !canJump1) vy1 += 0.22;
        if (crouch2 && !canJump2) vy2 += 0.22;

        y1 += vy1;
        y2 += vy2;

        ResolveVertical(ref y1, ref vy1, prevY1, x1, frameWidth, frameHeight, groundY, platforms, out canJump1);
        ResolveVertical(ref y2, ref vy2, prevY2, x2, frameWidth, frameHeight, groundY, platforms, out canJump2);

        int top1 = (int)Math.Round(y1);
        int top2 = (int)Math.Round(y2);

        // spawn queued shots after updated positions
        if (pendingShot1 != 0 && shootCd1 == 0)
        {
            bool heavy = pendingShot1 == 2;
            int dir1 = faceRight1 ? +1 : -1;
            int spawnX1 = dir1 > 0 ? x1 + frameWidth : x1 - 1;
            projectiles.Add(new Projectile(spawnX1, top1 + 1, dir1, 1, heavy));
            shootCd1 = heavy ? shootCooldownTicks + 4 : shootCooldownTicks;
            pendingShot1 = 0;
        }

        if (pendingShot2 != 0 && shootCd2 == 0)
        {
            bool heavy = pendingShot2 == 2;
            int dir2 = faceRight2 ? +1 : -1;
            int spawnX2 = dir2 > 0 ? x2 + frameWidth : x2 - 1;
            projectiles.Add(new Projectile(spawnX2, top2 + 1, dir2, 2, heavy));
            shootCd2 = heavy ? shootCooldownTicks + 4 : shootCooldownTicks;
            pendingShot2 = 0;
        }

        if (shootCd1 > 0) shootCd1--;
        if (shootCd2 > 0) shootCd2--;

        // update projectiles: move + bounds + lifetime
        for (int i = projectiles.Count - 1; i >= 0; i--)
        {
            var p = projectiles[i];
            p.PrevX = p.X;
            p.X += p.Dir * projectileSpeed;
            p.LifeTicks--;

            int px = (int)Math.Round(p.X);
            int py = p.Y;

            if (p.LifeTicks <= 0 || px < 0 || px >= w || py < sceneTop || py > groundY)
                projectiles.RemoveAt(i);
        }

        // projectile vs projectile collisions (different owners)
        var remove = new bool[projectiles.Count];
        for (int i = 0; i < projectiles.Count; i++)
        {
            if (remove[i]) continue;

            for (int j = i + 1; j < projectiles.Count; j++)
            {
                if (remove[j]) continue;

                var a = projectiles[i];
                var b = projectiles[j];

                if (a.Owner == b.Owner) continue;
                if (a.Y != b.Y) continue;

                bool overlapNow = Math.Abs(a.X - b.X) <= (a.HitRadius + b.HitRadius);
                bool crossed =
                    (a.PrevX < b.PrevX && a.X >= b.X) ||
                    (a.PrevX > b.PrevX && a.X <= b.X);

                if (!overlapNow && !crossed) continue;

                shakeTimer = Math.Max(shakeTimer, 3);

                // heavy beats small
                if (a.IsHeavy && !b.IsHeavy)
                {
                    remove[j] = true;
                    continue;
                }

                if (!a.IsHeavy && b.IsHeavy)
                {
                    remove[i] = true;
                    break;
                }

                // small vs small OR heavy vs heavy
                remove[i] = true;
                remove[j] = true;
                break;
            }
        }

        for (int i = projectiles.Count - 1; i >= 0; i--)
        {
            if (remove[i]) projectiles.RemoveAt(i);
        }

        // projectile vs players
        for (int i = projectiles.Count - 1; i >= 0; i--)
        {
            var p = projectiles[i];
            int px = (int)Math.Round(p.X);
            int py = p.Y;

            if (iFrame1 == 0 &&
                p.Owner != 1 &&
                PointInPlayerHitbox(px, py, x1, top1, crouch1, frameWidth, frameHeight))
            {
                hitFlash1 = hitFlashDuration;
                iFrame1 = iFrameDuration;

                if (crouch1)
                {
                    // heavy chips guard for 1
                    lives1 = Math.Max(0, lives1 - (p.IsHeavy ? 1 : 0));
                    x1 = Math.Clamp(x1 + p.Dir * (p.IsHeavy ? 3 : 2), 0, maxX);
                }
                else
                {
                    lives1 = Math.Max(0, lives1 - p.Damage);
                    x1 = Math.Clamp(x1 + p.Dir * (p.IsHeavy ? 2 : 1), 0, maxX);
                }

                projectiles.RemoveAt(i);
                continue;
            }

            if (iFrame2 == 0 &&
                p.Owner != 2 &&
                PointInPlayerHitbox(px, py, x2, top2, crouch2, frameWidth, frameHeight))
            {
                hitFlash2 = hitFlashDuration;
                iFrame2 = iFrameDuration;

                if (crouch2)
                {
                    lives2 = Math.Max(0, lives2 - (p.IsHeavy ? 1 : 0));
                    x2 = Math.Clamp(x2 + p.Dir * (p.IsHeavy ? 3 : 2), 0, maxX);
                }
                else
                {
                    lives2 = Math.Max(0, lives2 - p.Damage);
                    x2 = Math.Clamp(x2 + p.Dir * (p.IsHeavy ? 2 : 1), 0, maxX);
                }

                projectiles.RemoveAt(i);
                continue;
            }
        }

        if (lives1 <= 0 || lives2 <= 0)
        {
            gameOver = true;
            winnerText = lives1 <= 0 && lives2 <= 0 ? "Draw!" : (lives1 <= 0 ? "P2 Wins!" : "P1 Wins!");
        }

        bool colliding = RectsOverlap(
            x1, top1, frameWidth, frameHeight,
            x2, top2, frameWidth, frameHeight);

        if (colliding && !wasColliding) shakeTimer = 8;
        wasColliding = colliding;

        int shakeX = 0;
        if (shakeTimer > 0)
        {
            shakeX = rng.Next(-2, 3);
            shakeTimer--;
        }

        var canvas = new char[sceneH, w];
        Fill(canvas, ' ');

        // background
        for (int sx = 2; sx < w - 2; sx += 13)
        {
            Put(canvas, 0, sx, '.');
            if (sceneH > 2) Put(canvas, 1, (sx + 5) % w, '.');
        }

        // platforms
        foreach (var p in platforms)
        {
            int py = p.Y - sceneTop;
            for (int i = 0; i < p.Width; i++)
                Put(canvas, py, p.X + i, '═');
        }

        // ground
        int groundLocal = groundY - sceneTop;
        for (int col = 0; col < w; col++)
        {
            canvas[groundLocal, col] = '─';
            if (groundLocal > 0 && col % 6 == 0) canvas[groundLocal - 1, col] = '^';
        }

        // pick frame set by facing
        var walkSet1 = faceRight1 ? frames : frames2;
        var walkSet2 = faceRight2 ? frames : frames2;

        var c1 = faceRight1 ? crouch1Frame : crouch2Frame;
        var c2 = faceRight2 ? crouch1Frame : crouch2Frame;

        var frame1 = crouch1 ? c1 : walkSet1[frameIndex1];
        var frame2 = crouch2 ? c2 : walkSet2[frameIndex2];

        int localTop1 = top1 - sceneTop;
        int localTop2 = top2 - sceneTop;

        bool drawP1 = hitFlash1 == 0 || (hitFlash1 % 2 == 0);
        bool drawP2 = hitFlash2 == 0 || (hitFlash2 % 2 == 0);

        if (drawP1)
        {
            for (int r = 0; r < frame1.Length; r++)
                PutText(canvas, localTop1 + r, x1, frame1[r]);
        }

        if (drawP2)
        {
            for (int r = 0; r < frame2.Length; r++)
                PutText(canvas, localTop2 + r, x2, frame2[r]);
        }

        // render with shake
        for (int r = 0; r < sceneH; r++)
        {
            Console.SetCursorPosition(0, sceneTop + r);
            var row = new char[w];
            for (int c = 0; c < w; c++) row[c] = canvas[r, c];

            string line = new string(row);
            if (shakeX > 0)
            {
                line = (new string(' ', shakeX) + line);
                line = line.Length > w ? line[..w] : line.PadRight(w);
            }
            else if (shakeX < 0)
            {
                int cut = -shakeX;
                line = cut >= line.Length ? "" : line[cut..];
                line = line.PadRight(w);
            }

            Console.Write(line);
        }

        // color P1 sprite
        Console.ForegroundColor = ConsoleColor.Red;
        if (drawP1)
        {
            for (int r = 0; r < frame1.Length; r++)
            {
                var line = frame1[r];
                int y = sceneTop + localTop1 + r;
                if (y < 0 || y >= h) continue;

                for (int c = 0; c < line.Length; c++)
                {
                    char ch = line[c];
                    if (ch == ' ') continue;

                    int sx = x1 + c + shakeX;
                    if (sx < 0 || sx >= w) continue;

                    Console.SetCursorPosition(sx, y);
                    Console.Write(ch);
                }
            }
        }
        Console.ResetColor();

        // color P2 sprite
        Console.ForegroundColor = ConsoleColor.Cyan;
        if (drawP2)
        {
            for (int r = 0; r < frame2.Length; r++)
            {
                var line = frame2[r];
                int y = sceneTop + localTop2 + r;
                if (y < 0 || y >= h) continue;

                for (int c = 0; c < line.Length; c++)
                {
                    char ch = line[c];
                    if (ch == ' ') continue;

                    int sx = x2 + c + shakeX;
                    if (sx < 0 || sx >= w) continue;

                    Console.SetCursorPosition(sx, y);
                    Console.Write(ch);
                }
            }
        }
        Console.ResetColor();

        // small blinking charged indicators
        bool chargeBlink = ((animTick / 8) % 2) == 0;
        if (chargeReady1 && chargeBlink)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            SafeWriteChar(x1 + frameWidth / 2 + shakeX, top1 - 1, '✦');
        }
        if (chargeReady2 && chargeBlink)
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            SafeWriteChar(x2 + frameWidth / 2 + shakeX, top2 - 1, '✦');
        }
        Console.ResetColor();

        // color projectiles by owner; heavy uses larger charge-shot look
        foreach (var p in projectiles)
        {
            int sx = (int)Math.Round(p.X) + shakeX;
            int sy = p.Y;

            if (sx < 0 || sx >= w || sy < sceneTop || sy > groundY) continue;

            Console.ForegroundColor = p.Owner == 1 ? ConsoleColor.Red : ConsoleColor.Cyan;

            if (!p.IsHeavy)
            {
                SafeWriteChar(sx, sy, '•');
            }
            else
            {
                // 3x3-ish charge-shot
                SafeWriteChar(sx, sy, '●');
                SafeWriteChar(sx - 1, sy, '◉');
                SafeWriteChar(sx + 1, sy, '◉');
                SafeWriteChar(sx, sy - 1, '◉');
                SafeWriteChar(sx, sy + 1, '◉');
                SafeWriteChar(sx - 1, sy - 1, '·');
                SafeWriteChar(sx + 1, sy - 1, '·');
                SafeWriteChar(sx - 1, sy + 1, '·');
                SafeWriteChar(sx + 1, sy + 1, '·');
            }
        }
        Console.ResetColor();

        // HUD
        string p1Hud = $"P1 {new string('♥', lives1)}";
        string p2Hud = $"{new string('♥', lives2)} P2";

        SafeWrite(0, 0, p1Hud);
        SafeWrite(Math.Max(0, w - p2Hud.Length), 0, p2Hud);
        SafeWrite(0, 1, "P1: A/D/W/S + F (hold >1s heavy) | P2: <-/->/Up/Down + Enter | Heavy chips guard | Ctrl+C");

        if (gameOver)
        {
            string msg = $" {winnerText} ";
            int mx = Math.Max(0, (w - msg.Length) / 2);
            int my = Math.Max(sceneTop, sceneTop + sceneH / 2);
            SafeWrite(mx, my, msg);
            await Task.Delay(1400, cts.Token);

            ClearInputBuffer();
            break;
        }

        if (hitFlash1 > 0) hitFlash1--;
        if (hitFlash2 > 0) hitFlash2--;
        if (iFrame1 > 0) iFrame1--;
        if (iFrame2 > 0) iFrame2--;

        animTick++;
        await Task.Delay(16, cts.Token);
    }
}
catch (TaskCanceledException)
{
    // expected on Ctrl+C
}
finally
{
    ClearInputBuffer();
    Console.CursorVisible = true;
    Console.SetCursorPosition(0, Math.Max(0, Console.WindowHeight - 1));
    Console.WriteLine();
}

static string[] ParseFrame(string raw) =>
    raw.Trim('\r', '\n')
       .Split('\n')
       .Select(line => line.TrimEnd('\r'))
       .ToArray();

static Platform[] BuildPlatforms(int w, int h)
{
    int groundY = h - 3;

    int pW = Math.Max(8, w / 9);
    int sideMargin = Math.Max(2, w / 10);

    int xLeftNear = sideMargin;
    int xRightNear = w - pW - sideMargin;

    int xLeftFar = Math.Max(sideMargin + pW + 2, w / 4 - pW / 2);
    int xRightFar = Math.Min(w - pW - sideMargin - pW - 2, (w * 3) / 4 - pW / 2);

    if (xLeftFar >= xRightFar)
    {
        xLeftFar = Math.Max(sideMargin + pW + 2, w / 3 - pW);
        xRightFar = Math.Min(w - pW - sideMargin - pW - 2, (w * 2) / 3);
    }

    int yLow = Math.Max(4, groundY - 5);
    int yHigh = Math.Max(4, groundY - 9);

    return
    [
        new Platform(xLeftNear, yLow, pW),
        new Platform(xLeftFar, yHigh, pW),
        new Platform(xRightFar, yHigh, pW),
        new Platform(xRightNear, yLow, pW)
    ];
}

static void ResolveVertical(
    ref double y,
    ref double vy,
    double prevY,
    int x,
    int spriteW,
    int spriteH,
    int groundY,
    Platform[] platforms,
    out bool canJump)
{
    canJump = false;
    int groundTop = groundY - spriteH;

    if (y >= groundTop)
    {
        y = groundTop;
        vy = 0;
        canJump = true;
    }

    foreach (var p in platforms)
    {
        int platformTop = p.Y - spriteH;

        if (!Overlap1D(x, x + spriteW - 1, p.X, p.X + p.Width - 1))
            continue;

        bool crossedTop = prevY <= platformTop && y >= platformTop && vy >= 0;
        if (crossedTop)
        {
            y = platformTop;
            vy = 0;
            canJump = true;
        }
    }

    if (y < 2)
    {
        y = 2;
        if (vy < 0) vy = 0;
    }
}

static bool PointInPlayerHitbox(int px, int py, int x, int top, bool crouching, int w, int h)
{
    int hitTop = top + (crouching ? 1 : 0);
    int hitH = Math.Max(1, h - (crouching ? 1 : 0));

    return px >= x && px < x + w &&
           py >= hitTop && py < hitTop + hitH;
}

static bool Overlap1D(int a1, int a2, int b1, int b2) => a1 <= b2 && a2 >= b1;

static string MirrorLine(string line)
{
    var arr = line.Reverse().ToArray();
    for (int i = 0; i < arr.Length; i++)
    {
        arr[i] = arr[i] switch
        {
            '/' => '\\',
            '\\' => '/',
            '(' => ')',
            ')' => '(',
            '<' => '>',
            '>' => '<',
            '[' => ']',
            ']' => '[',
            _ => arr[i]
        };
    }
    return new string(arr);
}

static bool RectsOverlap(int x1, int y1, int w1, int h1, int x2, int y2, int w2, int h2)
{
    return x1 < x2 + w2 &&
           x1 + w1 > x2 &&
           y1 < y2 + h2 &&
           y1 + h1 > y2;
}

static void Fill(char[,] canvas, char ch)
{
    int rows = canvas.GetLength(0);
    int cols = canvas.GetLength(1);
    for (int r = 0; r < rows; r++)
        for (int c = 0; c < cols; c++)
            canvas[r, c] = ch;
}

static void Put(char[,] canvas, int row, int col, char ch)
{
    if (row < 0 || col < 0) return;
    if (row >= canvas.GetLength(0) || col >= canvas.GetLength(1)) return;
    canvas[row, col] = ch;
}

static void PutText(char[,] canvas, int row, int col, string text)
{
    if (row < 0 || row >= canvas.GetLength(0) || col >= canvas.GetLength(1)) return;
    for (int i = 0; i < text.Length; i++)
    {
        int x = col + i;
        if (x < 0 || x >= canvas.GetLength(1)) continue;
        canvas[row, x] = text[i];
    }
}

static void SafeWrite(int left, int top, string text)
{
    int w = Console.WindowWidth;
    int h = Console.WindowHeight;
    if (left < 0 || top < 0 || top >= h || left >= w) return;

    Console.SetCursorPosition(left, top);
    string clipped = text.Length > (w - left) ? text[..Math.Max(0, w - left)] : text;
    Console.Write(clipped.PadRight(Math.Max(0, w - left)));
}

static void SafeWriteChar(int x, int y, char ch)
{
    int w = Console.WindowWidth;
    int h = Console.WindowHeight;
    if (x < 0 || y < 0 || x >= w || y >= h) return;

    Console.SetCursorPosition(x, y);
    Console.Write(ch);
}

static void ClearInputBuffer()
{
    while (Console.KeyAvailable)
        Console.ReadKey(intercept: true);

    IntPtr hIn = NativeConsole.GetStdHandle(NativeConsole.STD_INPUT_HANDLE);
    if (hIn != IntPtr.Zero && hIn != new IntPtr(-1))
        NativeConsole.FlushConsoleInputBuffer(hIn);
}

static bool IsKeyDown(ConsoleKey key)
{
    return (NativeInput.GetAsyncKeyState((int)key) & 0x8000) != 0;
}

internal static class NativeInput
{
    [DllImport("user32.dll")]
    internal static extern short GetAsyncKeyState(int vKey);
}

internal static class NativeConsole
{
    internal const int STD_INPUT_HANDLE = -10;

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool FlushConsoleInputBuffer(IntPtr hConsoleInput);
}

readonly record struct Platform(int X, int Y, int Width);

sealed class Projectile
{
    public double X;
    public double PrevX;
    public int Y;
    public int Dir;   // -1 left, +1 right
    public int Owner; // 1 or 2
    public bool IsHeavy;
    public int LifeTicks;

    public int Damage => IsHeavy ? 2 : 1;
    public double HitRadius => IsHeavy ? 1.6 : 0.4;

    public Projectile(double x, int y, int dir, int owner, bool isHeavy)
    {
        X = x;
        PrevX = x;
        Y = y;
        Dir = dir;
        Owner = owner;
        IsHeavy = isHeavy;
        LifeTicks = isHeavy ? 220 : 150;
    }
}