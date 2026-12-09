#!/usr/bin/env python3
"""Headless end-to-end test of the mapping geometry (PolygonMesh, PolygonMeshInstance3D).

A C# probe builds a small map the way a mapper would with the block, boolean and texture tools:

  RoomA, RoomB  hollow blocks (8 x 3 x 8 m, 0.25 m walls) that share a wall
  doorway       a box subtracted from both rooms where they meet
  textures      a floor material fitted to RoomA's floor, a checker wall material elsewhere

It saves the map as text (.tscn) and binary (.scn) scenes, reloads both with the cache bypassed, and checks that:

  - the polygon data and face materials survive the round trip, and the baked ArrayMesh is not saved
  - each node rebuilt its render mesh (bounds, one surface per material)
  - static collision exists: a ray hits the floor, a ray through the doorway passes, a ray into the wall hits it
  - the selection and texture tool extras work from C#: edge ribs, shortest face path, faces by normal,
    texture scale steps, the Fast Texture Tool mapping, and hotspot rectangles kept on a saved material
  - map-level features survive the round trip and work in the game: lightmap UV2 unwrapped in the editor
    process is stored and baked, the tint multiplies vertex colors, a hide-in-game clip brush has collision
    but no render mesh
  - a PolygonMeshCompiler3D merges the rooms into chunks: the sources stop rendering and colliding on
    their own, the chunks carry packed lightmap UV2, and the same rays hit or pass
  - PolygonMeshBrush paints, fills and displaces through the scripting API

Needs a .NET (mono) editor build with its GodotSharp directory next to the binary, and the dotnet SDK.
Prints IRON_MAPPING_CHECK lines and IRON_MAPPING_PASS / IRON_MAPPING_FAIL.
"""

import argparse
import os
import re
import subprocess
import tempfile
from pathlib import Path
from xml.sax.saxutils import escape

from engine_defaults import default_engine

PROBE = r"""using Godot;
using System;
using System.Collections.Generic;

public partial class Probe : Node
{
    private readonly List<string> _failures = new();

    private void Check(bool condition, string name)
    {
        GD.Print($"IRON_MAPPING_CHECK {(condition ? "ok" : "FAILED")} {name}");
        if (!condition)
        {
            _failures.Add(name);
        }
    }

    private static int[] AllFaces(PolygonMesh mesh)
    {
        var faces = new int[mesh.GetFaceCount()];
        for (int i = 0; i < faces.Length; i++)
        {
            faces[i] = i;
        }
        return faces;
    }

    private static PolygonMeshInstance3D Room(string name, Vector3 position, Material walls)
    {
        var mesh = PolygonMesh.CreateHollowBox(new Aabb(new Vector3(-4, 0, -4), new Vector3(8, 3, 8)), 0.25f, walls);
        var node = new PolygonMeshInstance3D { Name = name, Position = position, PolygonMesh = mesh };
        mesh.TextureAlignToGrid(AllFaces(mesh), new Transform3D(Basis.Identity, position));
        return node;
    }

    private static Dictionary<string, string> Snapshot(Node map)
    {
        var result = new Dictionary<string, string>();
        foreach (string name in new[] { "RoomA", "RoomB" })
        {
            var node = map.GetNode<PolygonMeshInstance3D>(name);
            result[name] = Json.Stringify(node.PolygonMesh.GetData());
        }
        return result;
    }

    private static int FloorFace(PolygonMesh mesh)
    {
        // The room's inner floor faces up at the top of the 0.25 m slab.
        for (int f = 0; f < mesh.GetFaceCount(); f++)
        {
            if (mesh.GetFaceNormal(f).Y > 0.99f && Mathf.Abs(mesh.GetFaceCenter(f).Y - 0.25f) < 0.01f && mesh.GetFaceCenter(f).Length() < 3.0f)
            {
                return f;
            }
        }
        return -1;
    }

    // The operations behind the modal mapping tools, through the C# API.
    private void ModalTools()
    {
        // Edge cut across a quad.
        var plane = PolygonMesh.CreatePlane(new Aabb(new Vector3(0, 0, 0), new Vector3(2, 0, 2)));
        var cut = plane.CutPath(new[] { new Vector3(1, 0, 0), new Vector3(1, 0, 2) });
        Check(cut.Count == 1 && plane.GetFaceCount() == 2, $"CutPath splits the quad ({plane.GetFaceCount()} faces)");

        // Loop cut around a box.
        var box = PolygonMesh.CreateBox(new Aabb(new Vector3(-1, -1, -1), new Vector3(2, 2, 2)));
        var edge = box.GetEdges()[0];
        var preview = box.GetLoopCutPoints(edge, 0.5f);
        var loop = box.LoopCut(edge, 0.5f);
        Check(preview.Length == 4 && loop.Count == 4 && box.GetFaceCount() == 10, $"LoopCut rings the box ({box.GetFaceCount()} faces)");

        // Bridge two open edges with three steps and a bend.
        var strips = new PolygonMesh();
        int a = strips.AddVertex(new Vector3(0, 0, 0));
        strips.AddVertex(new Vector3(1, 0, 0));
        strips.AddVertex(new Vector3(1, 0, 1));
        strips.AddVertex(new Vector3(0, 0, 1));
        strips.AddFace(new[] { a, a + 1, a + 2, a + 3 });
        int b = strips.AddVertex(new Vector3(3, 0, 0));
        strips.AddVertex(new Vector3(4, 0, 0));
        strips.AddVertex(new Vector3(4, 0, 1));
        strips.AddVertex(new Vector3(3, 0, 1));
        strips.AddFace(new[] { b, b + 1, b + 2, b + 3 });
        var bridged = strips.BridgeEdgesInterpolated(
            new Godot.Collections.Array<Vector2I> { new Vector2I(a + 1, a + 2) },
            new Godot.Collections.Array<Vector2I> { new Vector2I(b, b + 3) }, 3, 0, 0.5f, 0.5f);
        Check(bridged.Length == 3 && strips.GetFaceCount() == 5, $"BridgeEdgesInterpolated adds three faces ({strips.GetFaceCount()} faces)");

        // Tunnel between two separate boxes' facing sides.
        var pair = PolygonMesh.CreateBox(new Aabb(new Vector3(-3, -1, -1), new Vector3(2, 2, 2)));
        pair.MergeMesh(PolygonMesh.CreateBox(new Aabb(new Vector3(1, -1, -1), new Vector3(2, 2, 2))), Transform3D.Identity);
        int left = -1, right = -1;
        for (int f = 0; f < pair.GetFaceCount(); f++)
        {
            Vector3 center = pair.GetFaceCenter(f);
            if (Mathf.IsEqualApprox(center.X, -1)) left = f;
            if (Mathf.IsEqualApprox(center.X, 1)) right = f;
        }
        var tunnel = left >= 0 && right >= 0 ? pair.BridgeFaces(new[] { left, right }, 2) : System.Array.Empty<int>();
        Check(tunnel.Length == 8 && pair.GetFaceCount() == 18, $"BridgeFaces joins the boxes ({pair.GetFaceCount()} faces)");

        // Cable and sweep.
        var cable = PolygonMesh.CreateCable(new[] { Vector3.Zero, new Vector3(4, 0, 0) }, 0.1f, 6, 0);
        Check(cable != null && cable.GetFaceCount() == 8 && Mathf.IsEqualApprox(cable.GetAabb().Size.X, 4), $"CreateCable builds a capped tube ({cable?.GetFaceCount()} faces)");
        var square = new[] { new Vector3(-0.5f, 0, -0.5f), new Vector3(0.5f, 0, -0.5f), new Vector3(0.5f, 0, 0.5f), new Vector3(-0.5f, 0, 0.5f) };
        var sweep = PolygonMesh.CreateSweep(square, new[] { Vector3.Zero, new Vector3(0, 3, 0) }, true);
        Check(sweep != null && sweep.GetFaceCount() == 4 && sweep.GetAabb().Size.IsEqualApprox(new Vector3(1, 3, 1)), $"CreateSweep builds a square tube ({sweep?.GetFaceCount()} faces)");

        // Walls offset to one side of the line.
        var walls = PolygonMesh.CreateWalls(new[] { Vector2.Zero, new Vector2(4, 0) }, 3, 0.5f, false, null, 0.25f);
        Check(walls != null && Mathf.IsEqualApprox(walls.GetAabb().Size.Z, 0.5f) && (Mathf.IsEqualApprox(walls.GetAabb().Position.Z, 0) || Mathf.IsEqualApprox(walls.GetAabb().End.Z, 0)), $"CreateWalls offset puts the line on a wall face ({walls?.GetAabb()})");
    }

    private Godot.Collections.Dictionary RayCast(Vector3 from, Vector3 to)
    {
        var space = GetViewport().World3D.DirectSpaceState;
        return space.IntersectRay(PhysicsRayQueryParameters3D.Create(from, to));
    }

    private async System.Threading.Tasks.Task CheckCompiler()
    {
        // Load the saved map below a compiler, as a level scene would.
        var scene = ResourceLoader.Load<PackedScene>("res://out/map.tscn", null, ResourceLoader.CacheMode.Ignore);
        var compiler = new PolygonMeshCompiler3D { Name = "Compiled", ChunkSize = 6.0f };
        compiler.AddChild(scene.Instantiate<Node3D>());
        AddChild(compiler);
        for (int i = 0; i < 3; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        }
        Check(compiler.IsActive() && compiler.IsCompiled(), "compiler compiled in the game");
        Check(compiler.GetSources().Count == 3, $"compiler took 3 sources ({compiler.GetSources().Count})");
        // RoomA's center lies in chunk x 0, RoomB's in chunk x 1: two render chunks.
        Check(compiler.GetChunkCount() == 2, $"two render chunks ({compiler.GetChunkCount()})");
        var map = compiler.GetChild<Node3D>(0);
        foreach (string name in new[] { "RoomA", "RoomB", "Clip" })
        {
            var node = map.GetNode<PolygonMeshInstance3D>(name);
            Check(node.IsCompiled() && node.GetBakedMesh().GetSurfaceCount() == 0 && !node.GetCollisionRid().IsValid, $"{name} renders and collides through the compiler");
        }
        for (int c = 0; c < compiler.GetChunkCount(); c++)
        {
            var chunk = compiler.GetChunkMesh(c);
            Check(chunk.GetSurfaceCount() >= 1 && (chunk.SurfaceGetFormat(0) & Mesh.ArrayFormat.FormatTexUV2) != 0, $"chunk {compiler.GetChunkCell(c)} has lightmap UV2");
            Check(chunk.LightmapSizeHint.X > 0, $"chunk {compiler.GetChunkCell(c)} lightmap size hint {chunk.LightmapSizeHint}");
        }
        var bake = compiler.GetBakeMeshes();
        Check(bake.Count == compiler.GetChunkCount() * 2 && compiler.GetBakeMeshInstance(0).IsValid, "compiler offers its chunks to LightmapGI");
        Check(compiler.GetBodyCount() == 2, $"one static body per chunk ({compiler.GetBodyCount()})");
        var floorHit = RayCast(new Vector3(0, 2, 0), new Vector3(0, -1, 0));
        Check(floorHit.Count > 0 && Mathf.Abs(((Vector3)floorHit["position"]).Y - 0.25f) < 0.01f, "compiled floor collides");
        Check(RayCast(new Vector3(2, 1, 0), new Vector3(6, 1, 0)).Count == 0, "compiled doorway passes");
        var clipHit = RayCast(new Vector3(8, 1, 0), new Vector3(11, 1, 0));
        Check(clipHit.Count > 0 && Mathf.Abs(((Vector3)clipHit["position"]).X - 9.5f) < 0.01f, "compiled clip brush collides");

        // Moving a source recompiles at the end of the frame.
        var roomB = map.GetNode<PolygonMeshInstance3D>("RoomB");
        roomB.Position += new Vector3(0, 0, 20);
        for (int i = 0; i < 3; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        Check(compiler.GetChunkCount() == 2 && compiler.GetChunkCell(1).Z == 3, "moved source recompiled into its new chunk");

        // Clearing hands rendering and collision back to the sources.
        compiler.Clear();
        Check(!roomB.IsCompiled() && roomB.GetBakedMesh().GetSurfaceCount() > 0 && roomB.GetCollisionRid().IsValid, "cleared compiler releases its sources");
        RemoveChild(compiler);
        compiler.QueueFree();
    }

    private void CheckBrush()
    {
        var mesh = PolygonMesh.CreatePlane(new Aabb(new Vector3(-2, 0, -2), new Vector3(4, 0, 4)), 3, 3);
        var brush = new PolygonMeshBrush { Radius = 0.5f, Strength = 1.0f, Hardness = 1.0f, Color = new Color(1, 0, 0) };
        Check(brush.Paint(mesh, Transform3D.Identity, Vector3.Zero, Vector3.Up) == 4, "brush paints the corners under it");
        brush.LimitMode = PolygonMeshBrush.LimitModeEnum.Faces;
        brush.LimitFaces = new[] { 0 };
        Check(brush.Fill(mesh) == 4 && brush.ResetFill(mesh) == 4, "brush fills and resets only the limited face");
        brush.LimitMode = PolygonMeshBrush.LimitModeEnum.None;
        brush.DisplaceMode = PolygonMeshBrush.DisplaceModeEnum.Raise;
        brush.DisplaceAmplitude = 0.5f;
        int raised = brush.Displace(mesh, Transform3D.Identity, Vector3.Zero, Vector3.Up, new Vector3(0, 5, 0), Vector3.Down);
        float top = 0;
        for (int v = 0; v < mesh.GetVertexCount(); v++)
        {
            top = Mathf.Max(top, mesh.GetVertexPosition(v).Y);
        }
        Check(raised == 1 && Mathf.IsEqualApprox(top, 0.5f), $"brush raises the vertex under it ({raised}, {top})");
    }

    public override async void _Ready()
    {
        try
        {
            var walls = new StandardMaterial3D { ResourceName = "Walls", AlbedoColor = new Color(0.8f, 0.8f, 0.8f) };
            var checker = Image.CreateEmpty(64, 64, false, Image.Format.Rgb8);
            for (int y = 0; y < 64; y++)
            {
                for (int x = 0; x < 64; x++)
                {
                    checker.SetPixel(x, y, ((x / 8 + y / 8) % 2 == 0) ? Colors.White : Colors.Gray);
                }
            }
            walls.AlbedoTexture = ImageTexture.CreateFromImage(checker);
            var floor = new StandardMaterial3D { ResourceName = "Floor", AlbedoColor = new Color(0.45f, 0.3f, 0.2f) };

            var map = new Node3D { Name = "Map" };
            AddChild(map);
            var roomA = Room("RoomA", Vector3.Zero, walls);
            var roomB = Room("RoomB", new Vector3(7.75f, 0, 0), walls);
            map.AddChild(roomA);
            map.AddChild(roomB);
            roomA.Owner = map;
            roomB.Owner = map;

            // Carve the doorway through the shared wall (x 3.75 to 4 in world space). The cutter's
            // faces line the opening, so it carries the wall material.
            var cutter = PolygonMesh.CreateBox(new Aabb(new Vector3(3.5f, 0.25f, -0.75f), new Vector3(0.75f, 2.0f, 1.5f)), walls);
            foreach (var room in new[] { roomA, roomB })
            {
                int before = room.PolygonMesh.GetFaceCount();
                bool carved = room.PolygonMesh.Boolean(cutter, room.Transform.AffineInverse(), PolygonMesh.BooleanOperation.Subtract);
                Check(carved && room.PolygonMesh.GetFaceCount() > before, $"{room.Name} doorway carved ({before} -> {room.PolygonMesh.GetFaceCount()} faces)");
            }

            int floorFace = FloorFace(roomA.PolygonMesh);
            Check(floorFace >= 0, "RoomA floor face found");
            roomA.PolygonMesh.SetFaceMaterial(new[] { floorFace }, floor);
            roomA.PolygonMesh.TextureFit(new[] { floorFace }, new Vector2(4, 4), false);
            ModalTools();

            Check(PolygonMesh.IsLightmapUnwrapAvailable(), "editor binary has the lightmap unwrapper");
            foreach (var room in new[] { roomA, roomB })
            {
                Check(room.PolygonMesh.GenerateLightmapUV2(0.25f) == Error.Ok, $"{room.Name} lightmap UV2 generated");
                Check(room.PolygonMesh.HasLightmapUV2() && room.PolygonMesh.IsLightmapUV2Current(), $"{room.Name} lightmap UV2 current");
            }
            roomB.Tint = new Color(0.5f, 0.5f, 0.5f);
            // A clip brush blocking the far end of RoomB: editor-only, still solid.
            var clip = new PolygonMeshInstance3D
            {
                Name = "Clip",
                PolygonMesh = PolygonMesh.CreateBox(new Aabb(new Vector3(9.5f, 0.25f, -3.75f), new Vector3(0.25f, 2.0f, 7.5f))),
                HideInGame = true,
            };
            map.AddChild(clip);
            clip.Owner = map;
            roomA.Rebuild();
            roomB.Rebuild();
            ToolExtras(floor);
            var original = Snapshot(map);

            var packed = new PackedScene();
            Check(packed.Pack(map) == Error.Ok, "map packed");
            DirAccess.MakeDirRecursiveAbsolute(ProjectSettings.GlobalizePath("res://out"));
            foreach (string path in new[] { "res://out/map.tscn", "res://out/map.scn" })
            {
                Check(ResourceSaver.Save(packed, path) == Error.Ok, $"saved {path}");
            }
            string text = FileAccess.GetFileAsString("res://out/map.tscn");
            Check(text.Contains("type=\"PolygonMesh\""), "text scene stores PolygonMesh resources");
            Check(!text.Contains("ArrayMesh"), "text scene does not store the baked ArrayMesh");
            map.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

            foreach (string path in new[] { "res://out/map.tscn", "res://out/map.scn" })
            {
                var scene = ResourceLoader.Load<PackedScene>(path, null, ResourceLoader.CacheMode.Ignore);
                Check(scene != null, $"loaded {path}");
                var loaded = scene.Instantiate<Node3D>();
                AddChild(loaded);
                for (int i = 0; i < 3; i++)
                {
                    await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
                }

                var snapshot = Snapshot(loaded);
                foreach (var pair in original)
                {
                    Check(snapshot[pair.Key] == pair.Value, $"{path} {pair.Key} polygon data round trip");
                }
                var a = loaded.GetNode<PolygonMeshInstance3D>("RoomA");
                var b = loaded.GetNode<PolygonMeshInstance3D>("RoomB");
                var floorMaterial = a.PolygonMesh.GetFaceMaterial(FloorFace(a.PolygonMesh)) as StandardMaterial3D;
                Check(floorMaterial != null && floorMaterial.AlbedoColor.IsEqualApprox(new Color(0.45f, 0.3f, 0.2f)), $"{path} floor material kept");
                var wallMaterial = a.PolygonMesh.GetFaceMaterial(0) as StandardMaterial3D;
                Check(wallMaterial != null && wallMaterial.AlbedoTexture != null, $"{path} wall texture kept");
                var hotspots = PolygonMesh.GetMaterialHotspotRects(floorMaterial);
                Check(hotspots.Count == 2 && hotspots[1].IsEqualApprox(new Rect2(0.5f, 0, 0.5f, 0.25f)), $"{path} floor hotspot rectangles kept ({hotspots.Count})");
                foreach (var room in new[] { a, b })
                {
                    var baked = room.GetBakedMesh();
                    Check(baked != null && room.Mesh == baked, $"{path} {room.Name} render mesh rebuilt");
                    Check(baked != null && baked.GetAabb().Size.IsEqualApprox(new Vector3(8, 3, 8)), $"{path} {room.Name} render bounds {baked?.GetAabb().Size}");
                    Check(room.GetCollisionRid().IsValid, $"{path} {room.Name} static body");
                }
                Check(a.GetBakedMesh().GetSurfaceCount() == 2, $"{path} RoomA has floor and wall surfaces ({a.GetBakedMesh().GetSurfaceCount()})");
                Check(a.PolygonMesh.HasLightmapUV2() && a.PolygonMesh.IsLightmapUV2Current(), $"{path} RoomA lightmap UV2 saved");
                Check((a.GetBakedMesh().SurfaceGetFormat(0) & Mesh.ArrayFormat.FormatTexUV2) != 0, $"{path} RoomA render mesh has UV2");
                Check(a.GetBakedMesh().LightmapSizeHint.X > 0, $"{path} RoomA lightmap size hint {a.GetBakedMesh().LightmapSizeHint}");
                var tinted = (Color[])b.GetBakedMesh().SurfaceGetArrays(0)[(int)Mesh.ArrayType.Color];
                Check(b.Tint.IsEqualApprox(new Color(0.5f, 0.5f, 0.5f)) && tinted.Length > 0 && Mathf.Abs(tinted[0].R - 0.5f) < 0.01f && Mathf.Abs(tinted[0].B - 0.5f) < 0.01f, $"{path} RoomB tint multiplies vertex colors");
                var clipNode = loaded.GetNode<PolygonMeshInstance3D>("Clip");
                Check(clipNode.HideInGame && clipNode.GetBakedMesh().GetSurfaceCount() == 0, $"{path} hide-in-game clip brush does not render in the game");
                var clipHit = RayCast(new Vector3(8, 1, 0), new Vector3(11, 1, 0));
                Check(clipHit.Count > 0 && Mathf.Abs(((Vector3)clipHit["position"]).X - 9.5f) < 0.01f, $"{path} hide-in-game clip brush still collides");

                var floorHit = RayCast(new Vector3(0, 2, 0), new Vector3(0, -1, 0));
                Check(floorHit.Count > 0 && Mathf.Abs(((Vector3)floorHit["position"]).Y - 0.25f) < 0.01f, $"{path} ray hits the floor");
                var doorHit = RayCast(new Vector3(2, 1, 0), new Vector3(6, 1, 0));
                Check(doorHit.Count == 0, $"{path} ray passes through the doorway");
                var wallHit = RayCast(new Vector3(2, 1, 2.5f), new Vector3(6, 1, 2.5f));
                Check(wallHit.Count > 0 && Mathf.Abs(((Vector3)wallHit["position"]).X - 3.75f) < 0.01f, $"{path} ray hits the shared wall");

                RemoveChild(loaded);
                loaded.QueueFree();
            }

            await CheckCompiler();
            CheckBrush();
        }
        catch (Exception e)
        {
            Check(false, "exception " + e);
        }
        GD.Print(_failures.Count == 0 ? "IRON_MAPPING_PASS" : $"IRON_MAPPING_FAIL {_failures.Count}");
        GetTree().Quit(_failures.Count == 0 ? 0 : 1);
    }

    // Selection and texture tool extras (ribs, paths, select by normal, scale steps, Fast Texture
    // Tool, hotspot rectangles) through the C# bindings.
    private void ToolExtras(StandardMaterial3D floor)
    {
        // 4 x 4 grid of 1 m quads on y = 0.
        var grid = PolygonMesh.CreatePlane(new Aabb(Vector3.Zero, new Vector3(4, 0, 4)), 3, 3);
        int GridFace(int x, int z)
        {
            for (int f = 0; f < grid.GetFaceCount(); f++)
            {
                if (grid.GetFaceCenter(f).IsEqualApprox(new Vector3(x + 0.5f, 0, z + 0.5f)))
                {
                    return f;
                }
            }
            return -1;
        }
        int Vertex(Vector3 p)
        {
            for (int v = 0; v < grid.GetVertexCount(); v++)
            {
                if (grid.GetVertexPosition(v).IsEqualApprox(p))
                {
                    return v;
                }
            }
            return -1;
        }

        var path = grid.FindShortestFacePath(GridFace(0, 0), GridFace(3, 0));
        Check(path.Length == 4, $"shortest face path across the grid ({path.Length} faces)");
        Check(grid.FindFacesByNormal(GridFace(1, 1)).Length == 16, "faces by normal floods the flat grid");

        // The line x = 2 crosses the grid; its ribs run across the whole grid through each of its 5 vertices.
        var line = new Godot.Collections.Array<Vector2I>();
        for (int z = 0; z < 4; z++)
        {
            int a = Vertex(new Vector3(2, 0, z));
            int b = Vertex(new Vector3(2, 0, z + 1));
            line.Add(new Vector2I(Math.Min(a, b), Math.Max(a, b)));
        }
        var ribs = grid.FindEdgeRibs(line);
        Check(ribs.Count == 20, $"edge ribs of a crossing line ({ribs.Count} edges)");

        int face = GridFace(0, 0);
        grid.TextureFit(new[] { face }, new Vector2(1, 1), false);
        var before = grid.GetFaceUvs(face);
        grid.TextureScaleBy(new[] { face }, new Vector2(2, 2));
        var after = grid.GetFaceUvs(face);
        Check(Mathf.IsEqualApprox((after[0] - after[2]).Length() * 2, (before[0] - before[2]).Length()), "scale step x2 halves the UV extent");

        var rect = new Rect2(0.5f, 0, 0.5f, 0.25f);
        var strip = new[] { GridFace(0, 0), GridFace(1, 0), GridFace(2, 0), GridFace(3, 0) };
        Check(grid.TextureMapToRect(strip, rect), "fast texture maps the strip");
        bool inside = true;
        foreach (int f in strip)
        {
            foreach (var uv in grid.GetFaceUvs(f))
            {
                inside &= uv.X >= rect.Position.X - 0.001f && uv.X <= rect.End.X + 0.001f && uv.Y >= rect.Position.Y - 0.001f && uv.Y <= rect.End.Y + 0.001f;
            }
        }
        Check(inside, "fast texture keeps the strip inside the rectangle");
        Check(grid.TextureMapToRect(strip, rect, PolygonMesh.FastTextureMapping.Planar, PolygonMesh.FastTextureFlags.FlipHorizontal, new Vector2(2, 1), new Vector3(1, 0, 0), new Vector3(0, 0, 1)), "planar fast texture with flags");

        var rects = new Godot.Collections.Array<Rect2> { new Rect2(0, 0, 0.5f, 0.5f), rect };
        PolygonMesh.SetMaterialHotspotRects(floor, rects);
        Check(PolygonMesh.GetMaterialHotspotRects(floor).Count == 2, "hotspot rectangles stored on the material");
        Check(PolygonMesh.MakeHotspotGrid(4, 2).Count == 8, "hotspot grid");

        // Connect vertex path (s&box ConnectVertexPath): a cut from (0,0,0) to (2,0,1) crosses the edge
        // x = 1 at z = 0.5, which gets a vertex, and splits the two faces it runs through.
        var cut = PolygonMesh.CreatePlane(new Aabb(Vector3.Zero, new Vector3(4, 0, 4)), 3, 3);
        int CutVertex(Vector3 p)
        {
            for (int v = 0; v < cut.GetVertexCount(); v++)
            {
                if (cut.GetVertexPosition(v).IsEqualApprox(p))
                {
                    return v;
                }
            }
            return -1;
        }
        var cutPath = new[] { CutVertex(Vector3.Zero), CutVertex(new Vector3(2, 0, 1)) };
        Check(cut.CanConnectVertexPath(cutPath) == PolygonMesh.ConnectVerticesResult.Success, "vertex path can be connected");
        Check(cut.ConnectVertexPath(cutPath), "connect vertex path across two faces");
        Check(cut.GetFaceCount() == 18 && cut.GetVertexCount() == 26, $"vertex path split two faces and one edge ({cut.GetFaceCount()} faces, {cut.GetVertexCount()} vertices)");
        Check(cut.CanConnectVertexPath(cutPath) == PolygonMesh.ConnectVerticesResult.AlreadyConnected, "connected vertex path is done");
        Check(cut.CanConnectVertexPath(new[] { 0 }) == PolygonMesh.ConnectVerticesResult.InvalidVertices, "one vertex is no path");

        // OBJ export of the mesh: one polygon per face, V flipped for OBJ.
        string obj = cut.ToObj("grid");
        Check(obj.Contains("\no grid\n") && obj.Split("\nf ").Length - 1 == 18, "OBJ export writes one f line per face");
    }
}
"""


def run(command, project, environment, timeout):
    try:
        result = subprocess.run(
            [str(value) for value in command],
            cwd=project,
            env=environment,
            capture_output=True,
            text=True,
            timeout=timeout,
        )
    except subprocess.TimeoutExpired as expired:
        out = expired.stdout.decode() if isinstance(expired.stdout, bytes) else (expired.stdout or "")
        err = expired.stderr.decode() if isinstance(expired.stderr, bytes) else (expired.stderr or "")
        print(out + err)
        raise SystemExit(f"Timed out after {timeout}s: {command[0]}")
    print(result.stdout, end="")
    print(result.stderr, end="")
    return result.returncode, result.stdout + result.stderr


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument(
        "--engine",
        type=Path,
        default=default_engine(),
        help=".NET editor binary (default: $IRON_ENGINE, else the installed app)",
    )
    parser.add_argument("--timeout", type=int, default=300)
    parser.add_argument("--project-dir", type=Path, help="Keep the generated project here")
    args = parser.parse_args()
    engine = args.engine.resolve(strict=True)
    sdk = engine.parent / "GodotSharp/Tools/nupkgs"
    versions = [
        re.fullmatch(r"Godot.NET.Sdk\.(.+)\.nupkg", path.name).group(1) for path in sdk.glob("Godot.NET.Sdk.*.nupkg")
    ]
    if len(versions) != 1:
        parser.error("Expected exactly one Godot.NET.Sdk version next to the engine")
    with tempfile.TemporaryDirectory(prefix="iron-mapping-") as directory:
        project = args.project_dir.resolve() if args.project_dir else Path(directory)
        project.mkdir(parents=True, exist_ok=True)
        environment = dict(os.environ, NUGET_PACKAGES=str(project / "packages"))
        (project / "project.iron").write_text(
            'config_version=5\n[application]\nconfig/name="Mapping end-to-end"\nrun/main_scene="res://Probe.tscn"\n'
            '[dotnet]\nproject/assembly_name="Probe"\n'
        )
        (project / "Probe.csproj").write_text(
            f'<Project Sdk="Godot.NET.Sdk/{versions[0]}"><PropertyGroup>'
            "<TargetFramework>net11.0</TargetFramework><EnableDynamicLoading>true</EnableDynamicLoading>"
            "</PropertyGroup></Project>"
        )
        (project / "NuGet.Config").write_text(
            f'<configuration><packageSources><clear/><add key="Iron" value="{escape(str(sdk))}"/>'
            '<add key="NuGet" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>'
        )
        (project / "Probe.cs").write_text(PROBE)
        (project / "Probe.tscn").write_text(
            '[gd_scene load_steps=2 format=3]\n[ext_resource type="Script" path="res://Probe.cs" id="1"]\n'
            '[node name="Probe" type="Node"]\nscript = ExtResource("1")\n'
        )
        code, text = run(["dotnet", "build", "Probe.csproj", "--nologo"], project, environment, 240)
        if code:
            raise SystemExit("dotnet build failed")
        code, text = run(
            [engine, "--headless", "--path", project, "--audio-driver", "Dummy"], project, environment, args.timeout
        )
        errors = [line for line in text.splitlines() if "ERROR:" in line]
        for line in errors:
            print("Engine error:", line)
        if "IRON_MAPPING_PASS" not in text or code or errors:
            raise SystemExit("Mapping end-to-end test failed")


if __name__ == "__main__":
    main()
