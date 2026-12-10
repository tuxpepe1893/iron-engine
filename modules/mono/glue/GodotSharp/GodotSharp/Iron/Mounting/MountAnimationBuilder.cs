// Written for Iron Engine. s&box turns AnimationSkeleton, AnimationClip and AnimationGraph mount resources into its own
// skeleton, clip and graph assets; this builds the Godot equivalents from the data a mount returns.

#nullable enable

using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Iron.Mounting;

/// <summary>Builds <c>Skeleton3D</c>, <c>Animation</c>, <c>AnimationLibrary</c> and <c>AnimationNodeStateMachine</c> from the data classes of a mount.</summary>
public static class MountAnimationBuilder
{
    /// <summary>The name of the <c>Skeleton3D</c> node in a built model. Animation tracks address bones as <c>Skeleton:bone</c> from the model's root.</summary>
    public const string SkeletonNodeName = "Skeleton";

    /// <summary>A <c>Skeleton3D</c> with the bones of <paramref name="data"/>, named <see cref="SkeletonNodeName"/>. Throws <see cref="System.IO.InvalidDataException"/>.</summary>
    public static Skeleton3D ToSkeleton(MountSkeletonData data)
    {
        data.Validate();
        var skeleton = new Skeleton3D { Name = SkeletonNodeName };
        foreach (var bone in data.Bones)
        {
            var index = skeleton.AddBone(bone.Name);
            skeleton.SetBoneParent(index, bone.Parent);
            var rotation = new Quaternion(bone.Rotation[0], bone.Rotation[1], bone.Rotation[2], bone.Rotation[3]).Normalized();
            var basis = new Basis(rotation).Scaled(new Vector3(bone.Scale[0], bone.Scale[1], bone.Scale[2]));
            var rest = new Transform3D(basis, new Vector3(bone.Position[0], bone.Position[1], bone.Position[2]));
            skeleton.SetBoneRest(index, rest);
            skeleton.SetBonePose(index, rest);
        }
        return skeleton;
    }

    /// <summary>An <c>Animation</c> with a track per <see cref="MountAnimationTrack"/>. Throws <see cref="System.IO.InvalidDataException"/>.</summary>
    public static Animation ToAnimation(MountAnimationData data)
    {
        data.Validate();
        var animation = new Animation
        {
            ResourceName = data.Name,
            Length = data.GetLength(),
            LoopMode = data.Loop ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None,
        };
        foreach (var source in data.Tracks)
        {
            var type = source.Kind switch
            {
                MountTrackKind.Position => Animation.TrackType.Position3D,
                MountTrackKind.Rotation => Animation.TrackType.Rotation3D,
                _ => Animation.TrackType.Scale3D,
            };
            var track = animation.AddTrack(type);
            animation.TrackSetPath(track, $"{SkeletonNodeName}:{source.Bone}");
            for (var key = 0; key < source.Times.Length; key++)
            {
                var v = source.Values;
                var offset = key * source.ValueSize;
                switch (source.Kind)
                {
                    case MountTrackKind.Position:
                        animation.PositionTrackInsertKey(track, source.Times[key], new Vector3(v[offset], v[offset + 1], v[offset + 2]));
                        break;
                    case MountTrackKind.Rotation:
                        animation.RotationTrackInsertKey(track, source.Times[key], new Quaternion(v[offset], v[offset + 1], v[offset + 2], v[offset + 3]).Normalized());
                        break;
                    default:
                        animation.ScaleTrackInsertKey(track, source.Times[key], new Vector3(v[offset], v[offset + 1], v[offset + 2]));
                        break;
                }
            }
        }
        return animation;
    }

    /// <summary>An <c>AnimationLibrary</c> holding the clips by their names.</summary>
    public static AnimationLibrary ToLibrary(IEnumerable<MountAnimationData> clips)
    {
        var library = new AnimationLibrary();
        foreach (var clip in clips)
            library.AddAnimation(clip.Name, ToAnimation(clip));
        return library;
    }

    /// <summary>A state machine that plays the graph's clips (by name, from the <c>AnimationPlayer</c> beside it). Throws <see cref="System.IO.InvalidDataException"/>.</summary>
    public static AnimationNodeStateMachine ToStateMachine(MountAnimationGraphData data)
    {
        data.Validate();
        var machine = new AnimationNodeStateMachine { ResourceName = data.Name };
        for (var i = 0; i < data.States.Count; i++)
            machine.AddNode(data.States[i].Name, new AnimationNodeAnimation { Animation = data.States[i].Clip }, new Vector2(240 * (i + 1), 0));
        machine.AddTransition("Start", data.Start.Length > 0 ? data.Start : data.States[0].Name,
            new AnimationNodeStateMachineTransition { AdvanceMode = AnimationNodeStateMachineTransition.AdvanceModeEnum.Auto });
        foreach (var move in data.Transitions)
            machine.AddTransition(move.From, move.To, new AnimationNodeStateMachineTransition { XfadeTime = move.Duration });
        return machine;
    }
}
