// Written for Iron Engine. s&box's AnimationSkeleton, AnimationClip and AnimationGraph resource types (ResourceType.cs)
// leave the format to the mount; these are the engine independent descriptions a mount returns from MountResourceLoader.Load
// for them, and the Godot integration (MountAnimationBuilder) turns them into a Skeleton3D scene, an Animation and a state machine.

using System.Globalization;

namespace Iron.Mounting;

/// <summary>One bone of a <see cref="MountSkeletonData"/>: its rest pose relative to its parent, in Godot's conventions (Y up, right handed).</summary>
public sealed class MountBoneData
{
    /// <summary>The bone's name. Unique in the skeleton: animation tracks and skin weights find the bone by it.</summary>
    public string Name { get; set; } = "";

    /// <summary>The index of the parent bone, or -1 for a root. A parent comes before its children.</summary>
    public int Parent { get; set; } = -1;

    /// <summary>The rest position relative to the parent: x, y, z.</summary>
    public float[] Position { get; set; } = [0f, 0f, 0f];

    /// <summary>The rest rotation relative to the parent as a quaternion: x, y, z, w.</summary>
    public float[] Rotation { get; set; } = [0f, 0f, 0f, 1f];

    /// <summary>The rest scale relative to the parent: x, y, z.</summary>
    public float[] Scale { get; set; } = [1f, 1f, 1f];
}

/// <summary>
/// A bone hierarchy. Return it from a loader of <see cref="ResourceType.AnimationSkeleton"/> for a scene with a
/// <c>Skeleton3D</c>; set it as <see cref="MountModelData.Skeleton"/> to skin a model.
/// </summary>
public sealed class MountSkeletonData
{
    /// <summary>The name of the skeleton, used for the name of the scene's root node. Optional.</summary>
    public string Name { get; set; } = "";

    /// <summary>The bones, parents first.</summary>
    public List<MountBoneData> Bones { get; } = new();

    /// <summary>Add a bone and return its index.</summary>
    public int AddBone(MountBoneData bone)
    {
        Bones.Add(bone);
        return Bones.Count - 1;
    }

    /// <summary>The index of the bone with this name, or -1.</summary>
    public int IndexOf(string name) => Bones.FindIndex(bone => bone.Name == name);

    /// <summary>Check names, parents and the transforms. Throws <see cref="InvalidDataException"/>.</summary>
    public void Validate()
    {
        if (Bones.Count == 0)
            throw new InvalidDataException("A skeleton needs at least one bone.");
        var names = new HashSet<string>();
        for (var i = 0; i < Bones.Count; i++)
        {
            var bone = Bones[i];
            if (bone.Name.Length == 0 || !names.Add(bone.Name))
                throw new InvalidDataException($"Bone {i} has an empty or duplicate name '{bone.Name}'.");
            if (bone.Parent < -1 || bone.Parent >= i)
                throw new InvalidDataException($"Bone '{bone.Name}' has parent {bone.Parent}; a parent must come before its children.");
            MountAnimationData.RequireLength(bone.Position, 3, $"Bone '{bone.Name}' Position");
            MountAnimationData.RequireLength(bone.Rotation, 4, $"Bone '{bone.Name}' Rotation");
            MountAnimationData.RequireLength(bone.Scale, 3, $"Bone '{bone.Name}' Scale");
        }
    }
}

/// <summary>What an animation track changes on a bone.</summary>
public enum MountTrackKind
{
    /// <summary>The bone's position relative to its parent, three floats per key.</summary>
    Position,

    /// <summary>The bone's rotation relative to its parent as a quaternion, four floats (x, y, z, w) per key.</summary>
    Rotation,

    /// <summary>The bone's scale, three floats per key.</summary>
    Scale,
}

/// <summary>The keys of one property of one bone.</summary>
public sealed class MountAnimationTrack
{
    /// <summary>The bone's name.</summary>
    public string Bone { get; set; } = "";

    /// <summary>The property.</summary>
    public MountTrackKind Kind { get; set; }

    /// <summary>The time of each key in seconds, ascending.</summary>
    public float[] Times { get; set; } = Array.Empty<float>();

    /// <summary>The value of each key: 3 floats for a position or scale, 4 for a rotation.</summary>
    public float[] Values { get; set; } = Array.Empty<float>();

    /// <summary>The floats in one key's value.</summary>
    public int ValueSize => Kind == MountTrackKind.Rotation ? 4 : 3;
}

/// <summary>
/// A skeletal animation. Return it from a loader of <see cref="ResourceType.AnimationClip"/> for an <c>Animation</c>, or add it to
/// <see cref="MountModelData.Animations"/> to play it from the model's <c>AnimationPlayer</c>.
/// </summary>
public sealed class MountAnimationData
{
    /// <summary>The clip's name. Optional.</summary>
    public string Name { get; set; } = "";

    /// <summary>The length in seconds, or 0 for the time of the last key.</summary>
    public float Length { get; set; }

    /// <summary>Whether the clip repeats.</summary>
    public bool Loop { get; set; }

    /// <summary>The tracks.</summary>
    public List<MountAnimationTrack> Tracks { get; } = new();

    /// <summary>The length, with the implicit one written out.</summary>
    public float GetLength() => Length > 0 ? Length : Tracks.Select(track => track.Times.Length == 0 ? 0f : track.Times[^1]).DefaultIfEmpty(0f).Max();

    /// <summary>Check the tracks. Throws <see cref="InvalidDataException"/>.</summary>
    public void Validate()
    {
        if (Tracks.Count == 0)
            throw new InvalidDataException("An animation needs at least one track.");
        for (var i = 0; i < Tracks.Count; i++)
        {
            var track = Tracks[i];
            var label = $"Track {i} ('{track.Bone}')";
            if (track.Bone.Length == 0)
                throw new InvalidDataException($"{label} has no bone.");
            if (track.Times.Length == 0 || track.Values.Length != track.Times.Length * track.ValueSize)
                throw new InvalidDataException($"{label} has {track.Times.Length} times and {track.Values.Length} floats, expected {track.ValueSize} per time.");
            for (var key = 0; key < track.Times.Length; key++)
            {
                if (track.Times[key] < 0 || (key > 0 && track.Times[key] < track.Times[key - 1]))
                    throw new InvalidDataException($"{label} has times that are negative or not ascending.");
            }
        }
        if (Length > 0 && Tracks.Any(track => track.Times[^1] > Length))
            throw new InvalidDataException("A track has a key after the end of the animation.");
    }

    internal static void RequireLength(float[] values, int count, string what)
    {
        if (values.Length != count)
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"{what} has {values.Length} floats, expected {count}."));
    }
}

/// <summary>A state of a <see cref="MountAnimationGraphData"/>: plays one clip.</summary>
public sealed class MountAnimationState
{
    /// <summary>The state's name.</summary>
    public string Name { get; set; } = "";

    /// <summary>The name of the clip to play, as it is named in the model's <c>AnimationPlayer</c>.</summary>
    public string Clip { get; set; } = "";
}

/// <summary>A move from one state to another.</summary>
public sealed class MountAnimationTransition
{
    /// <summary>The state moved from.</summary>
    public string From { get; set; } = "";

    /// <summary>The state moved to.</summary>
    public string To { get; set; } = "";

    /// <summary>The cross fade time in seconds.</summary>
    public float Duration { get; set; }
}

/// <summary>
/// An animation graph reduced to what it is in a state machine: states that play clips, and the moves between them.
/// Return it from a loader of <see cref="ResourceType.AnimationGraph"/> for an <c>AnimationNodeStateMachine</c>.
/// </summary>
public sealed class MountAnimationGraphData
{
    /// <summary>The graph's name. Optional.</summary>
    public string Name { get; set; } = "";

    /// <summary>The state the machine starts in. Empty means the first state.</summary>
    public string Start { get; set; } = "";

    /// <summary>The states.</summary>
    public List<MountAnimationState> States { get; } = new();

    /// <summary>The moves between states.</summary>
    public List<MountAnimationTransition> Transitions { get; } = new();

    /// <summary>Check the names. Throws <see cref="InvalidDataException"/>.</summary>
    public void Validate()
    {
        if (States.Count == 0)
            throw new InvalidDataException("A graph needs at least one state.");
        var names = new HashSet<string>();
        foreach (var state in States)
        {
            if (state.Name.Length == 0 || state.Name is "Start" or "End" || !names.Add(state.Name))
                throw new InvalidDataException($"State '{state.Name}' has an empty, reserved or duplicate name.");
        }
        if (Start.Length > 0 && !names.Contains(Start))
            throw new InvalidDataException($"The start state '{Start}' does not exist.");
        foreach (var move in Transitions)
        {
            if (!names.Contains(move.From) || !names.Contains(move.To))
                throw new InvalidDataException($"The transition '{move.From}' to '{move.To}' names a state that does not exist.");
        }
    }
}
