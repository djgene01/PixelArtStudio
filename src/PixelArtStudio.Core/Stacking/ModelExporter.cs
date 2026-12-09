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

    /// <summary>
    /// Export the sprite's stack rig (<see cref="SpriteDocument.StackRig"/>) as a skeleton with its animations. Null means
    /// "rigged when the sprite has a rig". A rigged export is solid voxels only.
    /// </summary>
    public bool? Rigged { get; set; }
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

        // Automatic: rigged only for solid voxels, so planes with a rig export unrigged. An explicit true with planes throws below.
        bool rigged = options.Rigged ?? (doc.StackRig != null && options.Style == ModelStyle.Voxels);
        if (rigged && doc.StackRig == null)
            throw new InvalidOperationException("The sprite has no stack rig to export. Add one, or export without the rig.");
        if (rigged && options.Style != ModelStyle.Voxels)
            throw new ArgumentException("A rigged model is exported as solid voxels. Choose the solid voxel shape, or export without the rig.");

        string name = Path.GetFileNameWithoutExtension(path);
        float size = (float)options.VoxelSize;
        VoxelModel model;
        byte[] glb;
        int triangles;
        if (rigged)
        {
            (glb, model, triangles) = ExportRigged(doc, options, name, size);
        }
        else if (options.Style == ModelStyle.Voxels)
        {
            model = VoxelModel.Build(doc, options.Stack);
            var quads = VoxelMesher.Mesh(model);
            glb = GlbWriter.Voxels(quads, size, options.Unlit, name);
            triangles = quads.Count * 2;
        }
        else
        {
            model = VoxelModel.Build(doc, options.Stack);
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

    /// <summary>
    /// The rigged export: one part per bone, meshed and written with its skeleton and animations. The returned model is the
    /// rest pose of the parts (<see cref="RiggedModel.Pose"/>), for previews.
    /// </summary>
    private static (byte[] Glb, VoxelModel Model, int Triangles) ExportRigged(SpriteDocument doc, ModelExportOptions options, string name, float size)
    {
        var rig = doc.StackRig!;
        var parts = RiggedModel.Build(doc, rig, options.Stack);
        var meshes = parts
            .Select(p => new GlbWriter.RigMesh(p.Bone, p.Model.SolidCount == 0 ? new List<MeshQuad>() : VoxelMesher.Mesh(p.Model)))
            .ToList();
        var first = parts[0].Model;
        var rest = StackPose.World(rig, StackPose.Sample(rig, null, 0), first.Thickness);
        var model = RiggedModel.Pose(parts, first.Width, first.Depth, first.Height, rest).Model;
        byte[] glb = GlbWriter.Rigged(meshes, rig, first.Width, first.Depth, first.Thickness, size, options.Unlit, name);
        return (glb, model, meshes.Sum(m => m.Quads.Count) * 2);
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
          #clip { position: fixed; right: 12px; top: 10px; font: inherit; }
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
        <select id="clip" hidden aria-label="Animation"></select>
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

        // Rigged models carry animations; a model without them plays nothing. The root node says which loop (extras).
        const mixer = new THREE.AnimationMixer(gltf.scene);
        const clock = new THREE.Clock();
        const clips = gltf.animations;
        const loops = gltf.parser.json.nodes?.[0]?.extras?.stackRig?.loop ?? {};
        const clip = document.getElementById('clip');
        let action = null;
        const play = (index) => {
          const animation = clips[index];
          if (action) action.stop();
          action = mixer.clipAction(animation);
          action.setLoop(loops[animation.name] === false ? THREE.LoopOnce : THREE.LoopRepeat);
          action.clampWhenFinished = true;
          action.play();
        };
        if (clips.length) {
          clips.forEach((animation, i) => clip.add(new Option(animation.name || 'Clip ' + (i + 1), i)));
          clip.hidden = false;
          clip.onchange = () => play(Number(clip.value));
          play(0);
        }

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
        renderer.setAnimationLoop(() => { mixer.update(clock.getDelta()); controls.update(); renderer.render(scene, camera); });
        info.textContent = 'Drag to turn, scroll to zoom, right-drag to move.';
        </script>
        </body>
        </html>
        """;
}
