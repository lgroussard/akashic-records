using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using NumericsQuaternion = System.Numerics.Quaternion;

namespace AkashicRecords.App.Views;

internal sealed class GlbViewport : UserControl
{
    private readonly Viewport3D _viewport = new();
    private readonly PerspectiveCamera _camera = new() { FieldOfView = 45, UpDirection = new Vector3D(0, 1, 0) };
    private readonly ModelVisual3D _model = new();
    private Point _dragStart;
    private bool _dragging;
    private Point3D _target;
    private double _distance = 5;
    private double _yaw = 0.6;
    private double _pitch = 0.35;

    public GlbViewport()
    {
        _viewport.Camera = _camera;
        // Désactive l'anti-aliasing du Viewport3D : gain de fluidité net, au prix de bords un peu crénelés.
        RenderOptions.SetEdgeMode(_viewport, EdgeMode.Aliased);
        var lights = new Model3DGroup();
        lights.Children.Add(new AmbientLight(Color.FromRgb(110, 110, 110)));
        lights.Children.Add(new DirectionalLight(Colors.White, new Vector3D(-1, -2, -3)));
        _viewport.Children.Add(new ModelVisual3D { Content = lights });
        _viewport.Children.Add(_model);
        _viewport.MouseDown += OnMouseDown;
        _viewport.MouseMove += OnMouseMove;
        _viewport.MouseUp += OnMouseUp;
        _viewport.MouseWheel += OnMouseWheel;
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x17, 0x17, 0x24)),
            ClipToBounds = true,
            Child = _viewport,
        };
        UpdateCamera();
    }

    public static (Model3DGroup Model, Rect3D Bounds) Read(string path) => GlbModelReader.Read(path);

    public void Clear()
    {
        _model.Content = null;
        _target = new Point3D();
        _distance = 5;
        UpdateCamera();
    }

    public void ShowModel(Model3DGroup model, Rect3D bounds)
    {
        _model.Content = model;
        _target = new Point3D(bounds.X + bounds.SizeX / 2, bounds.Y + bounds.SizeY / 2, bounds.Z + bounds.SizeZ / 2);
        var diameter = Math.Max(bounds.SizeX, Math.Max(bounds.SizeY, bounds.SizeZ));
        _distance = Math.Max(diameter * 2.8, 0.2);
        _yaw = 0.6;
        _pitch = 0.35;
        UpdateCamera();
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        _dragStart = e.GetPosition(_viewport);
        _dragging = true;
        _viewport.CaptureMouse();
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || e.LeftButton != MouseButtonState.Pressed) return;
        var point = e.GetPosition(_viewport);
        _yaw += (point.X - _dragStart.X) * 0.01;
        _pitch = Math.Clamp(_pitch + (point.Y - _dragStart.Y) * 0.01, -1.45, 1.45);
        _dragStart = point;
        UpdateCamera();
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        _dragging = false;
        _viewport.ReleaseMouseCapture();
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        _distance = Math.Clamp(_distance * (e.Delta > 0 ? 0.85 : 1.18), 0.05, 1_000_000);
        UpdateCamera();
        e.Handled = true;
    }

    private void UpdateCamera()
    {
        var horizontal = _distance * Math.Cos(_pitch);
        var position = new Point3D(
            _target.X + horizontal * Math.Sin(_yaw),
            _target.Y + _distance * Math.Sin(_pitch),
            _target.Z + horizontal * Math.Cos(_yaw));
        _camera.Position = position;
        _camera.LookDirection = _target - position;
        _camera.NearPlaneDistance = Math.Max(0.001, _distance / 10000);
        _camera.FarPlaneDistance = Math.Max(1000, _distance * 100);
    }
}

internal static class GlbModelReader
{
    private const uint Magic = 0x46546C67;
    private const uint JsonChunk = 0x4E4F534A;
    private const uint BinaryChunk = 0x004E4942;
    private const int MaxFileBytes = 512 * 1024 * 1024;
    private const int MaxVertices = 2_000_000;

    /// <summary>Regroupe toutes les primitives qui partagent un matériau en un seul maillage (moins d'objets WPF = rendu plus fluide).</summary>
    private sealed class MeshBuilder(Material material, bool textured)
    {
        public MeshGeometry3D Mesh { get; } = new();
        public Material Material { get; } = material;
        public bool Textured { get; } = textured;
    }

    public static (Model3DGroup Model, Rect3D Bounds) Read(string path)
    {
        try { return ReadCore(path); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException("La structure du fichier GLB est incorrecte.", e);
        }
    }

    private static (Model3DGroup Model, Rect3D Bounds) ReadCore(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > MaxFileBytes) throw new InvalidDataException("Le fichier dépasse la limite d'aperçu de 512 Mo.");
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 20 || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0, 4)) != Magic)
            throw new InvalidDataException("Ce fichier n'est pas un GLB valide.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4, 4)) != 2)
            throw new InvalidDataException("Seuls les fichiers GLB version 2 sont pris en charge.");
        var declaredLength = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8, 4));
        if (declaredLength != bytes.Length) throw new InvalidDataException("La taille déclarée dans le GLB est incorrecte.");

        var jsonOffset = -1;
        var jsonLength = 0;
        var binaryOffset = -1;
        var binaryLength = 0;
        var offset = 12;
        while (offset < bytes.Length)
        {
            if (bytes.Length - offset < 8) throw new InvalidDataException("Bloc GLB incomplet.");
            var chunkLength = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, 4)));
            var chunkType = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 4, 4));
            offset += 8;
            if (chunkLength < 0 || chunkLength > bytes.Length - offset) throw new InvalidDataException("Taille de bloc GLB incorrecte.");
            if (chunkType == JsonChunk && jsonOffset < 0) { jsonOffset = offset; jsonLength = chunkLength; }
            else if (chunkType == BinaryChunk && binaryOffset < 0) { binaryOffset = offset; binaryLength = chunkLength; }
            offset += chunkLength;
        }
        if (jsonOffset < 0 || binaryOffset < 0) throw new InvalidDataException("Le GLB ne contient pas ses blocs JSON et binaires.");

        var jsonText = Encoding.UTF8.GetString(bytes, jsonOffset, jsonLength).TrimEnd('\0', ' ', '\r', '\n', '\t');
        using var document = JsonDocument.Parse(jsonText);
        var root = document.RootElement;
        var buffers = root.GetProperty("buffers");
        if (buffers.GetArrayLength() != 1 || buffers[0].TryGetProperty("uri", out _))
            throw new InvalidDataException("Ce GLB dépend d'un fichier externe et ne peut pas être affiché seul.");
        var binary = bytes.AsMemory(binaryOffset, binaryLength);
        var declaredBufferLength = buffers[0].GetProperty("byteLength").GetInt32();
        if (declaredBufferLength < 0 || declaredBufferLength > binary.Length)
            throw new InvalidDataException("Le bloc binaire ne correspond pas au buffer déclaré.");

        var accessors = root.GetProperty("accessors");
        var views = root.GetProperty("bufferViews");
        var meshes = root.GetProperty("meshes");
        var materials = root.TryGetProperty("materials", out var matArray) ? matArray : default;
        var result = new Model3DGroup();
        var bounds = Rect3D.Empty;
        var vertexTotal = 0;
        var builders = new Dictionary<int, MeshBuilder>();
        var imageCache = new Dictionary<int, BitmapSource?>();

        ImageBrush? TextureBrush(int materialIndex)
        {
            if (materialIndex < 0 || materials.ValueKind != JsonValueKind.Array) return null;
            var gltfMaterial = materials[materialIndex];
            if (!gltfMaterial.TryGetProperty("pbrMetallicRoughness", out var pbr) ||
                !pbr.TryGetProperty("baseColorTexture", out var textureInfo))
                return null;
            var textureIndex = textureInfo.GetProperty("index").GetInt32();
            if (!imageCache.TryGetValue(textureIndex, out var bitmap))
            {
                bitmap = LoadTexture(textureIndex, root, views, binary);
                imageCache[textureIndex] = bitmap;
            }
            return bitmap is null ? null : new ImageBrush(bitmap);
        }

        MeshBuilder BuilderFor(int materialIndex)
        {
            if (builders.TryGetValue(materialIndex, out var existing)) return existing;
            var textureBrush = TextureBrush(materialIndex);
            Brush brush = textureBrush ?? (Brush)new SolidColorBrush(MaterialColor(materialIndex, materials));
            brush.Freeze();
            var diffuse = new DiffuseMaterial(brush);
            diffuse.Freeze();
            var created = new MeshBuilder(diffuse, textureBrush is not null);
            builders[materialIndex] = created;
            return created;
        }

        void AddMesh(int meshIndex, Matrix4x4 transform)
        {
            var primitives = meshes[meshIndex].GetProperty("primitives");
            foreach (var primitive in primitives.EnumerateArray())
            {
                if (primitive.TryGetProperty("mode", out var mode) && mode.GetInt32() != 4)
                    throw new InvalidDataException("Le modèle contient une primitive qui n'est pas un triangle.");
                var attributes = primitive.GetProperty("attributes");
                if (!attributes.TryGetProperty("POSITION", out var positionAccessor))
                    throw new InvalidDataException("Une primitive du modèle n'a pas de positions.");
                var points = ReadPositions(positionAccessor.GetInt32(), accessors, views, binary, transform);
                vertexTotal = checked(vertexTotal + points.Count);
                if (vertexTotal > MaxVertices) throw new InvalidDataException("Le modèle dépasse la limite de 2 millions de sommets.");
                var indices = primitive.TryGetProperty("indices", out var indexAccessor)
                    ? ReadIndices(indexAccessor.GetInt32(), accessors, views, binary)
                    : Enumerable.Range(0, points.Count).ToList();
                if (indices.Count == 0 || indices.Count % 3 != 0 || indices.Any(i => i < 0 || i >= points.Count))
                    throw new InvalidDataException("Les triangles du modèle sont incomplets ou incorrects.");

                var materialIndex = primitive.TryGetProperty("material", out var materialRef) ? materialRef.GetInt32() : -1;
                var builder = BuilderFor(materialIndex);
                List<Point>? uvs = null;
                if (builder.Textured && attributes.TryGetProperty("TEXCOORD_0", out var uvAccessor))
                    uvs = ReadTexCoords(uvAccessor.GetInt32(), accessors, views, binary, points.Count);

                var baseIndex = builder.Mesh.Positions.Count;
                foreach (var point in points)
                {
                    builder.Mesh.Positions.Add(point);
                    bounds.Union(point);
                }
                foreach (var vertexIndex in indices) builder.Mesh.TriangleIndices.Add(baseIndex + vertexIndex);
                if (builder.Textured)
                    for (var v = 0; v < points.Count; v++)
                        builder.Mesh.TextureCoordinates.Add(uvs is null ? new Point(0, 0) : uvs[v]);
            }
        }

        if (root.TryGetProperty("nodes", out var nodes))
        {
            var parents = new HashSet<int>();
            foreach (var node in nodes.EnumerateArray())
                if (node.TryGetProperty("children", out var children))
                    foreach (var child in children.EnumerateArray()) parents.Add(child.GetInt32());

            var roots = root.TryGetProperty("scenes", out var scenes)
                ? scenes[root.TryGetProperty("scene", out var activeScene) ? activeScene.GetInt32() : 0]
                    .GetProperty("nodes").EnumerateArray().Select(n => n.GetInt32()).ToList()
                : Enumerable.Range(0, nodes.GetArrayLength()).Where(i => !parents.Contains(i)).ToList();
            var active = new HashSet<int>();
            void Visit(int index, Matrix4x4 parent, int depth)
            {
                if (depth > 128 || !active.Add(index)) throw new InvalidDataException("Le graphe de nœuds du GLB est invalide.");
                var node = nodes[index];
                var world = NodeTransform(node) * parent;
                if (node.TryGetProperty("mesh", out var mesh)) AddMesh(mesh.GetInt32(), world);
                if (node.TryGetProperty("children", out var children))
                    foreach (var child in children.EnumerateArray()) Visit(child.GetInt32(), world, depth + 1);
                active.Remove(index);
            }

            foreach (var node in roots) Visit(node, Matrix4x4.Identity, 0);
        }
        else
        {
            for (var i = 0; i < meshes.GetArrayLength(); i++) AddMesh(i, Matrix4x4.Identity);
        }

        foreach (var entry in builders.Values)
        {
            AddNormals(entry.Mesh);
            entry.Mesh.Freeze();
            var geometry = new GeometryModel3D(entry.Mesh, entry.Material) { BackMaterial = entry.Material };
            geometry.Freeze();
            result.Children.Add(geometry);
        }

        if (result.Children.Count == 0 || bounds.IsEmpty) throw new InvalidDataException("Le GLB ne contient aucun maillage triangulé.");
        result.Freeze();
        return (result, bounds);
    }

    private static Matrix4x4 NodeTransform(JsonElement node)
    {
        if (node.TryGetProperty("matrix", out var matrix))
        {
            var values = matrix.EnumerateArray().Select(v => v.GetSingle()).ToArray();
            if (values.Length != 16) throw new InvalidDataException("Transformation GLB incorrecte.");
            return new Matrix4x4(
                values[0], values[1], values[2], values[3],
                values[4], values[5], values[6], values[7],
                values[8], values[9], values[10], values[11],
                values[12], values[13], values[14], values[15]);
        }

        static float[] Values(JsonElement parent, string name, float[] defaults) =>
            parent.TryGetProperty(name, out var item) ? item.EnumerateArray().Select(v => v.GetSingle()).ToArray() : defaults;

        var translation = Values(node, "translation", [0, 0, 0]);
        var rotation = Values(node, "rotation", [0, 0, 0, 1]);
        var scale = Values(node, "scale", [1, 1, 1]);
        if (translation.Length != 3 || rotation.Length != 4 || scale.Length != 3)
            throw new InvalidDataException("Transformation GLB incorrecte.");
        var quaternion = new NumericsQuaternion(rotation[0], rotation[1], rotation[2], rotation[3]);
        if (quaternion.LengthSquared() < 1e-12f) throw new InvalidDataException("Rotation GLB incorrecte.");
        quaternion = NumericsQuaternion.Normalize(quaternion);
        return Matrix4x4.CreateScale(scale[0], scale[1], scale[2])
               * Matrix4x4.CreateFromQuaternion(quaternion)
               * Matrix4x4.CreateTranslation(translation[0], translation[1], translation[2]);
    }

    private static List<Point3D> ReadPositions(int index, JsonElement accessors, JsonElement views, ReadOnlyMemory<byte> binary, Matrix4x4 transform)
    {
        var accessor = accessors[index];
        if (accessor.GetProperty("componentType").GetInt32() != 5126 ||
            accessor.GetProperty("type").GetString() != "VEC3" ||
            (accessor.TryGetProperty("normalized", out var normalized) && normalized.GetBoolean()))
            throw new InvalidDataException("Les positions doivent être des vecteurs float32.");
        var count = accessor.GetProperty("count").GetInt32();
        if (count < 1 || count > MaxVertices) throw new InvalidDataException("Nombre de sommets incorrect.");
        var view = views[accessor.GetProperty("bufferView").GetInt32()];
        var viewOffset = view.TryGetProperty("byteOffset", out var vo) ? vo.GetInt32() : 0;
        var accessorOffset = accessor.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0;
        var stride = view.TryGetProperty("byteStride", out var bs) ? bs.GetInt32() : 12;
        var start = checked(viewOffset + accessorOffset);
        var viewEnd = checked(viewOffset + view.GetProperty("byteLength").GetInt32());
        if (stride < 12 || start < viewOffset || checked((long)start + (long)(count - 1) * stride + 12) > viewEnd || viewEnd > binary.Length)
            throw new InvalidDataException("Les positions dépassent le buffer binaire.");

        var points = new List<Point3D>(count);
        for (var i = 0; i < count; i++)
        {
            var at = checked(start + i * stride);
            var x = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(binary.Span.Slice(at, 4)));
            var y = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(binary.Span.Slice(at + 4, 4)));
            var z = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(binary.Span.Slice(at + 8, 4)));
            var point = Vector3.Transform(new Vector3(x, y, z), transform);
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || !float.IsFinite(point.Z))
                throw new InvalidDataException("Le modèle contient une position non finie.");
            points.Add(new Point3D(point.X, point.Y, point.Z));
        }
        return points;
    }

    /// <summary>Lit les UV (float32 VEC2). Retourne null si le format n'est pas pris en charge : la primitive s'affichera alors sans texture.</summary>
    private static List<Point>? ReadTexCoords(int index, JsonElement accessors, JsonElement views, ReadOnlyMemory<byte> binary, int expectedCount)
    {
        var accessor = accessors[index];
        if (accessor.GetProperty("componentType").GetInt32() != 5126 ||
            accessor.GetProperty("type").GetString() != "VEC2" ||
            accessor.GetProperty("count").GetInt32() != expectedCount ||
            !accessor.TryGetProperty("bufferView", out var viewRef))
            return null;
        var view = views[viewRef.GetInt32()];
        var viewOffset = view.TryGetProperty("byteOffset", out var vo) ? vo.GetInt32() : 0;
        var accessorOffset = accessor.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0;
        var stride = view.TryGetProperty("byteStride", out var bs) ? bs.GetInt32() : 8;
        var start = checked(viewOffset + accessorOffset);
        var viewEnd = checked(viewOffset + view.GetProperty("byteLength").GetInt32());
        if (stride < 8 || start < viewOffset ||
            checked((long)start + (long)(expectedCount - 1) * stride + 8) > viewEnd || viewEnd > binary.Length)
            throw new InvalidDataException("Les coordonnées de texture dépassent le buffer binaire.");

        var uvs = new List<Point>(expectedCount);
        for (var i = 0; i < expectedCount; i++)
        {
            var at = checked(start + i * stride);
            var u = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(binary.Span.Slice(at, 4)));
            var v = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(binary.Span.Slice(at + 4, 4)));
            // glTF et WPF ont tous deux l'origine (0,0) en haut à gauche de l'image : pas d'inversion de V.
            uvs.Add(new Point(float.IsFinite(u) ? u : 0, float.IsFinite(v) ? v : 0));
        }
        return uvs;
    }

    /// <summary>Décode une image intégrée au GLB (PNG/JPEG). Retourne null si elle est externe ou illisible.</summary>
    private static BitmapSource? LoadTexture(int textureIndex, JsonElement root, JsonElement views, ReadOnlyMemory<byte> binary)
    {
        if (!root.TryGetProperty("textures", out var textures) || !root.TryGetProperty("images", out var images)) return null;
        var image = images[textures[textureIndex].GetProperty("source").GetInt32()];
        if (!image.TryGetProperty("bufferView", out var viewRef)) return null;
        var view = views[viewRef.GetInt32()];
        var viewOffset = view.TryGetProperty("byteOffset", out var vo) ? vo.GetInt32() : 0;
        var length = view.GetProperty("byteLength").GetInt32();
        if (viewOffset < 0 || length <= 0 || checked(viewOffset + length) > binary.Length)
            throw new InvalidDataException("Une texture dépasse le buffer binaire.");
        try
        {
            using var stream = new MemoryStream(binary.Slice(viewOffset, length).ToArray());
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or InvalidOperationException)
        {
            return null;
        }
    }

    private static List<int> ReadIndices(int index, JsonElement accessors, JsonElement views, ReadOnlyMemory<byte> binary)
    {
        var accessor = accessors[index];
        if (accessor.GetProperty("type").GetString() != "SCALAR") throw new InvalidDataException("Les indices du GLB ne sont pas scalaires.");
        var component = accessor.GetProperty("componentType").GetInt32();
        var bytesPerIndex = component switch { 5121 => 1, 5123 => 2, 5125 => 4, _ => 0 };
        if (bytesPerIndex == 0) throw new InvalidDataException("Type d'indice GLB non pris en charge.");
        var count = accessor.GetProperty("count").GetInt32();
        if (count < 1 || count > MaxVertices * 3) throw new InvalidDataException("Nombre d'indices incorrect.");
        var view = views[accessor.GetProperty("bufferView").GetInt32()];
        var viewOffset = view.TryGetProperty("byteOffset", out var vo) ? vo.GetInt32() : 0;
        var accessorOffset = accessor.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0;
        var start = checked(viewOffset + accessorOffset);
        var end = checked(start + count * bytesPerIndex);
        if (start < viewOffset || end > checked(viewOffset + view.GetProperty("byteLength").GetInt32()) || end > binary.Length)
            throw new InvalidDataException("Les indices dépassent le buffer binaire.");

        var indices = new List<int>(count);
        for (var i = 0; i < count; i++)
        {
            var at = start + i * bytesPerIndex;
            indices.Add(component switch
            {
                5121 => binary.Span[at],
                5123 => BinaryPrimitives.ReadUInt16LittleEndian(binary.Span.Slice(at, 2)),
                _ => checked((int)BinaryPrimitives.ReadUInt32LittleEndian(binary.Span.Slice(at, 4))),
            });
        }
        return indices;
    }

    private static void AddNormals(MeshGeometry3D mesh)
    {
        var normals = new Vector3D[mesh.Positions.Count];
        for (var i = 0; i < mesh.TriangleIndices.Count; i += 3)
        {
            var a = mesh.TriangleIndices[i];
            var b = mesh.TriangleIndices[i + 1];
            var c = mesh.TriangleIndices[i + 2];
            var ab = mesh.Positions[b] - mesh.Positions[a];
            var ac = mesh.Positions[c] - mesh.Positions[a];
            var normal = Vector3D.CrossProduct(ab, ac);
            if (normal.LengthSquared < 1e-20) continue;
            normals[a] += normal;
            normals[b] += normal;
            normals[c] += normal;
        }

        foreach (var normal in normals)
        {
            var result = normal;
            if (result.LengthSquared < 1e-20) result = new Vector3D(0, 1, 0);
            else result.Normalize();
            mesh.Normals.Add(result);
        }
    }

    private static Color MaterialColor(int materialIndex, JsonElement materials)
    {
        var rgba = new[] { 0.72f, 0.72f, 0.76f, 1f };
        if (materialIndex >= 0 && materials.ValueKind == JsonValueKind.Array)
        {
            var material = materials[materialIndex];
            if (material.TryGetProperty("pbrMetallicRoughness", out var pbr) &&
                pbr.TryGetProperty("baseColorFactor", out var factor))
            {
                var values = factor.EnumerateArray().Select(v => v.GetSingle()).ToArray();
                if (values.Length != 4) throw new InvalidDataException("Couleur GLB incorrecte.");
                rgba = values;
            }
        }
        static byte Channel(float value) => (byte)Math.Clamp((int)Math.Round(Math.Clamp(value, 0, 1) * 255), 0, 255);
        return Color.FromArgb(Channel(rgba[3]), Channel(rgba[0]), Channel(rgba[1]), Channel(rgba[2]));
    }
}
