using System.Net;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Core.Stacking;

public enum ModelStyle
{
    /// <summary>A solid mesh of coloured cubes (only the visible faces). Looks right from every angle.</summary>
    Voxels,

    /// <summary>Flat textured planes stacked on top of each other, the classic sprite-stacking look.</summary>
    Planes,
}

public sealed class ModelExportOptions
{
    public const double DefaultVoxelSize = 0.1, MinVoxelSize = 0.001, MaxVoxelSize = 100;

    public StackOptions Stack { get; set; } = new();
    public ModelStyle Style { get; set; } = ModelStyle.Voxels;

    /// <summary>Length of one pixel in three.js units.</summary>
    public double VoxelSize { get; set; } = DefaultVoxelSize;

    /// <summary>Show the exact pixel colours, ignoring the scene's lights.</summary>
    public bool Unlit { get; set; }

    /// <summary>Also write <c>{name}.viewer.html</c>, a web page that shows the model with three.js.</summary>
    public bool WriteViewer { get; set; }
}

/// <param name="Triangles">Triangles in the exported mesh.</param>
public sealed record ModelExportResult(IReadOnlyList<string> Files, VoxelModel Model, int Triangles);

public static class ModelExporter
{
    public const string Extension = ".glb";

    /// <summary>The three.js release the preview page loads from the jsDelivr CDN.</summary>
    public const string ThreeVersion = "0.187.0";

    /// <summary>Builds the stack and writes it as a <c>.glb</c> file.</summary>
    /// <exception cref="InvalidOperationException">There is nothing to build, or the model is too large.</exception>
    public static ModelExportResult Export(SpriteDocument doc, string path, ModelExportOptions options)
    {
        if (!(options.VoxelSize >= ModelExportOptions.MinVoxelSize && options.VoxelSize <= ModelExportOptions.MaxVoxelSize))
            throw new InvalidOperationException(
                $"Voxel size must be {ModelExportOptions.MinVoxelSize} to {ModelExportOptions.MaxVoxelSize}.");

        var model = VoxelModel.Build(doc, options.Stack);
        string name = Path.GetFileNameWithoutExtension(path);
        float size = (float)options.VoxelSize;
        byte[] glb;
        int triangles;
        if (options.Style == ModelStyle.Voxels)
        {
            var quads = VoxelMesher.Mesh(model);
            glb = GlbWriter.Voxels(quads, size, options.Unlit, name);
            triangles = quads.Count * 2;
        }
        else
        {
            glb = GlbWriter.Planes(model, size, options.Unlit, name);
            triangles = model.Height * GlbWriter.PlanesPerVoxel * 2;
        }

        SafeFile.Write(path, stream => stream.Write(glb));
        var files = new List<string> { path };
        if (options.WriteViewer)
        {
            string viewer = ViewerPath(path);
            SafeFile.WriteAllText(viewer, ViewerHtml(name, glb));
            files.Add(viewer);
        }
        return new ModelExportResult(files, model, triangles);
    }

    public static string ViewerPath(string modelPath) => Path.ChangeExtension(modelPath, ".viewer.html");

    /// <summary>A single page that holds the model and shows it with three.js, so it opens straight from disk.</summary>
    public static string ViewerHtml(string name, byte[] glb) =>
        Template.Replace("{{TITLE}}", WebUtility.HtmlEncode(name))
            .Replace("{{VERSION}}", ThreeVersion)
            .Replace("{{MODEL}}", Convert.ToBase64String(glb));

    private const string Template = """
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>{{TITLE}} - three.js</title>
        <style>
          html, body { margin: 0; height: 100%; overflow: hidden; background: #1b1d24; color: #cfd3dc; font: 13px system-ui, sans-serif; }
          canvas { display: block; }
          #info { position: fixed; left: 12px; bottom: 10px; pointer-events: none; }
        </style>
        <script type="importmap">
        {
          "imports": {
            "three": "https://cdn.jsdelivr.net/npm/three@{{VERSION}}/build/three.module.js",
            "three/addons/": "https://cdn.jsdelivr.net/npm/three@{{VERSION}}/examples/jsm/"
          }
        }
        </script>
        </head>
        <body>
        <div id="info">Loading three.js (needs an internet connection)...</div>
        <script type="module">
        import * as THREE from 'three';
        import { OrbitControls } from 'three/addons/controls/OrbitControls.js';
        import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js';

        const info = document.getElementById('info');
        const renderer = new THREE.WebGLRenderer({ antialias: true });
        renderer.setPixelRatio(window.devicePixelRatio);
        renderer.setSize(window.innerWidth, window.innerHeight);
        document.body.appendChild(renderer.domElement);

        const scene = new THREE.Scene();
        scene.background = new THREE.Color('#1b1d24');
        scene.add(new THREE.AmbientLight(0xffffff, 1.7));
        const sun = new THREE.DirectionalLight(0xffffff, 1.9);
        sun.position.set(3, 8, 5);
        scene.add(sun);

        const camera = new THREE.PerspectiveCamera(35, window.innerWidth / window.innerHeight, 0.001, 100000);
        const controls = new OrbitControls(camera, renderer.domElement);
        controls.autoRotate = true;
        controls.enableDamping = true;

        const bytes = Uint8Array.from(atob('{{MODEL}}'), c => c.charCodeAt(0));
        const gltf = await new GLTFLoader().parseAsync(bytes.buffer, '');
        scene.add(gltf.scene);

        const box = new THREE.Box3().setFromObject(gltf.scene);
        const centre = box.getCenter(new THREE.Vector3());
        const radius = box.getSize(new THREE.Vector3()).length() / 2;
        const distance = radius / Math.sin(THREE.MathUtils.degToRad(camera.fov / 2)) * Math.max(1, 1 / camera.aspect) * 1.1;
        camera.position.set(0.5, 0.65, 0.8).normalize().multiplyScalar(distance).add(centre);
        controls.target.copy(centre);

        const grid = new THREE.GridHelper(radius * 4, 16, 0x454a58, 0x30343f);
        grid.position.y = box.min.y - radius * 0.002;
        scene.add(grid);

        window.addEventListener('resize', () => {
          camera.aspect = window.innerWidth / window.innerHeight;
          camera.updateProjectionMatrix();
          renderer.setSize(window.innerWidth, window.innerHeight);
        });
        renderer.setAnimationLoop(() => { controls.update(); renderer.render(scene, camera); });
        info.textContent = 'Drag to turn, scroll to zoom, right-drag to move.';
        </script>
        </body>
        </html>
        """;
}
