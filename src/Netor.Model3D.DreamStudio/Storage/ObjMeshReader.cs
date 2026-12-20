using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Netor.Model3D.DreamStudio.Model;

namespace Netor.Model3D.DreamStudio.Storage;

// 仅支持离线转换后的三角 OBJ。绝不解析 mtl、纹理、外部引用或工作包。
internal static class ObjMeshReader
{
    private const int MaxBytes = 64 * 1024 * 1024;
    private const int MaxPositions = 250_000, MaxFaces = 250_000, MaxNormals = 3 * MaxFaces;
    private const int MaxLine = 4096;

    public static ReferenceMesh Read(string path) => Read(path, CancellationToken.None);

    public static ReferenceMesh Read(string path, CancellationToken token) => ReadCore(path, token, null);

    public static (ReferenceMesh Mesh, string SourceSha256) ReadWithHash(string path, CancellationToken token)
    {
        using var sha256 = SHA256.Create();
        var mesh = ReadCore(path, token, sha256);
        return (mesh, Convert.ToHexString(sha256.Hash!));
    }

    private static ReferenceMesh ReadCore(string path, CancellationToken token, SHA256? sha256)
    {
        token.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal) || fullPath.StartsWith("//", StringComparison.Ordinal) ||
            !Path.GetExtension(fullPath).Equals(".obj", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected a local .obj file.");
        if (OperatingSystem.IsWindows() && new DriveInfo(Path.GetPathRoot(fullPath)!).DriveType == DriveType.Network)
            throw new InvalidDataException("Network drives are not supported.");
        using var file = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.SequentialScan);
        if (file.Length > MaxBytes) throw new InvalidDataException("OBJ exceeds 64 MiB.");
        // Parse 读至 EOF，摘要覆盖解码前的原始字节（包括 BOM、注释和换行）。
        using Stream? hashed = sha256 is null ? null : new CryptoStream(file, sha256, CryptoStreamMode.Read, leaveOpen: true);
        using var reader = new StreamReader(hashed ?? file, new UTF8Encoding(false, true), false, 16 * 1024, leaveOpen: true);
        return Parse(reader, Path.GetFileName(fullPath), token);
    }

    internal static ReferenceMesh Parse(TextReader reader, string name, CancellationToken token = default)
    {
        List<Vector3> positions = [], normals = [];
        List<MeshTriangle> faces = [];
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        int line = 0, textures = 0, length = 0;
        char[] block = new char[16384];
        char[] buffer = new char[MaxLine];
        int count;
        while ((count = reader.Read(block, 0, block.Length)) > 0)
        {
            token.ThrowIfCancellationRequested();
            for (int i = 0; i < count; i++)
            {
                char ch = block[i];
                if (ch == '\n')
                {
                    Consume(buffer.AsSpan(0, length));
                    length = 0;
                }
                else
                {
                    if (length == MaxLine) throw new InvalidDataException($"OBJ line {line + 1}: exceeds {MaxLine} chars.");
                    buffer[length++] = ch;
                }
            }
        }
        if (length > 0) Consume(buffer.AsSpan(0, length));
        token.ThrowIfCancellationRequested();
        if (faces.Count == 0) throw new InvalidDataException("OBJ contains no triangle faces.");
        return new ReferenceMesh(name, positions, normals, faces, new MeshBounds(min, max));

        InvalidDataException Error(string detail) => new($"OBJ line {line}: {detail}");

        float Number(ReadOnlySpan<char> value)
        {
            if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float n) ||
                !float.IsFinite(n) || Math.Abs(n) > 1e12f) throw Error("Invalid or out-of-range number.");
            return n;
        }

        int Index(ReadOnlySpan<char> value, int available)
        {
            if (!int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int id) ||
                id == 0 || id > available || id < -available) throw Error("Invalid or unresolved index.");
            return id > 0 ? id : available + id + 1;
        }

        MeshCorner Corner(ReadOnlySpan<char> text)
        {
            int first = text.IndexOf('/'), last = text.LastIndexOf('/');
            if (first <= 0 || last == first || last == text.Length - 1) throw Error("Expected v//vn or v/vt/vn.");
            if (last > first + 1) Index(text[(first + 1)..last], textures);
            return new(Index(text[..first], positions.Count), Index(text[(last + 1)..], normals.Count));
        }

        void Consume(ReadOnlySpan<char> text)
        {
            line++;
            if (line == 1) text = text.TrimStart('\uFEFF');
            int hash = text.IndexOf('#');
            if (hash >= 0) text = text[..hash];
            ReadOnlySpan<char> op = Next(ref text);
            if (op.IsEmpty || op is "o" or "g" or "s" or "usemtl" or "mtllib") return;
            if (op is "v" or "vn")
            {
                Vector3 vector = new(Number(Next(ref text)), Number(Next(ref text)), Number(Next(ref text)));
                if (op is "v")
                {
                    if (positions.Count >= MaxPositions) throw Error("Vertex budget exceeded.");
                    min = Vector3.Min(min, vector);
                    max = Vector3.Max(max, vector);
                    positions.Add(vector);
                }
                else
                {
                    if (normals.Count >= MaxNormals || vector.LengthSquared() < 1e-20f) throw Error("Invalid normal or normal budget exceeded.");
                    normals.Add(vector);
                }
            }
            else if (op is "vt")
            {
                if (++textures > MaxNormals) throw Error("UV budget exceeded.");
                Number(Next(ref text));
                for (int i = 0; i < 2 && !text.Trim().IsEmpty; i++) Number(Next(ref text));
            }
            else if (op is "f")
            {
                if (faces.Count >= MaxFaces) throw Error("Triangle budget exceeded.");
                var a = Corner(Next(ref text));
                var b = Corner(Next(ref text));
                var c = Corner(Next(ref text));
                var origin = positions[a.VertexId - 1];
                var cross = Vector3.Cross(positions[b.VertexId - 1] - origin, positions[c.VertexId - 1] - origin);
                if (cross == Vector3.Zero) throw Error("Degenerate triangle.");
                faces.Add(new(faces.Count + 1, a, b, c));
            }
            else throw Error("Unsupported OBJ directive.");
            if (!text.Trim().IsEmpty) throw Error("Unexpected fields; triangulate faces first.");
        }
    }

    private static ReadOnlySpan<char> Next(ref ReadOnlySpan<char> text)
    {
        text = text.TrimStart();
        int end = text.IndexOfAny(' ', '\t', '\r');
        if (end < 0) end = text.Length;
        var value = text[..end];
        text = text[end..];
        return value;
    }
}
