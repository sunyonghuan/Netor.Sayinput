using System.Runtime.InteropServices;

namespace Netor.Model3D.DreamStudio.Rendering;

internal sealed partial class Figure
{
    // 肩孔由矩形经纬网转入圆形臂环。只取原四边形的边，避免三角剖分的对角线引入左右偏差。
    private static void FairShoulder(FigureSurface surface, int[][] rows, int[] socket, int capStart, int side)
    {
        const int width = 6, height = 3, capRings = 4, fade = 5;
        const int front = SocketHalf, back = 3 * SocketHalf, midBack = ArmSides / 2;
        const int top = ChestOpening + 2 * SocketHalf;
        var patch = new List<FigureSurface.Stencil>(352);
        int Chest(int row, int column) => rows[row][(TrunkSides + side * column) % TrunkSides];
        int Arm(int ring, int i) => capStart + ring * ArmSides + (i + ArmSides) % ArmSides;

        for (int i = -fade; i <= midBack + fade; i++)
        {
            int seam = socket[(i + ArmSides) % ArmSides];
            float t = 1 + Math.Min(0, Math.Min(i, midBack - i)) / (float)(fade + 1);
            float weight = t * t * (3 - 2 * t);
            for (int ring = 0; ring < capRings; ring++)
            {
                patch.Add(new(Arm(ring, i), weight * (capRings - ring) / (capRings + 1),
                    Arm(ring, i - 1), Arm(ring, i + 1), ring == 0 ? seam : Arm(ring - 1, i), Arm(ring + 1, i)));
            }

            // 前后侧沿胸环向内，顶弧沿躯干向上。仅两个上角同时向两个方向展开。
            int direction = i <= front ? -1 : 1;
            int row = top - Math.Max(0, Math.Max(front - i, i - back));
            int column = TrunkSides / 4 + Math.Clamp(i - 2 * SocketHalf, -SocketHalf, SocketHalf);
            bool corner = i is front or back;
            int columns = i > front && i < back ? 1 : width;
            int levels = i >= front && i <= back ? height : 1;
            for (int y = 0; y < levels; y++)
            for (int x = 0; x < columns; x++)
            {
                int r = row + y, c = column + direction * x;
                int left = Chest(r, c - 1), right = Chest(r, c + 1);
                int down = Chest(r - 1, c), up = Chest(r + 1, c);
                int extra = -1;
                if (x == 0 && y == 0)
                {
                    if (corner) extra = Arm(0, i);
                    else if (i < front) right = Arm(0, i);
                    else if (i > back) left = Arm(0, i);
                    else down = Arm(0, i);
                }
                float w = weight * (1 - x / (float)width) * (1 - y / (float)height);
                patch.Add(new(Chest(r, c), w, left, right, down, up, extra));
            }
        }
        surface.Relax(CollectionsMarshal.AsSpan(patch), .65f, .007f, 6);
    }
}
