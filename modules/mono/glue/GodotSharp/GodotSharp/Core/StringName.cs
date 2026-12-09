using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Godot.NativeInterop;

#nullable enable

namespace Godot
{
    /// <summary>
    /// StringNames are immutable strings designed for general-purpose representation of unique names.
    /// StringName ensures that only one instance of a given name exists (so two StringNames with the
    /// same value are the same object).
    /// Comparing them is much faster than with regular strings, because only the pointers are compared,
    /// not the whole strings.
    /// </summary>
    public sealed class StringName : IDisposable, IEquatable<StringName?>
    {
        internal godot_string_name.movable NativeValue;

        private WeakReference<IDisposable>? _weakReferenceToSelf;

        // Instances created by the implicit string -> StringName conversion, shared while they are alive.
        // The dictionary only holds weak references, an entry is removed when its StringName is disposed or finalized.
        private static readonly ConcurrentDictionary<string, WeakReference<IDisposable>> _stringNameCache = new();
        // The key this instance is published under in the cache, null when it is not in the cache.
        private string? _cacheKey;
        // The string returned by ToString(), computed on first use (a StringName is immutable).
        private string? _outputString;

        ~StringName()
        {
            Dispose(false);
        }

        /// <summary>
        /// Disposes of this <see cref="StringName"/>.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        public void Dispose(bool disposing)
        {
            if (_cacheKey is not null && _weakReferenceToSelf is not null)
            {
                _stringNameCache.TryRemove(new KeyValuePair<string, WeakReference<IDisposable>>(_cacheKey, _weakReferenceToSelf));
            }

            // Always dispose `NativeValue` even if disposing is true
            NativeValue.DangerousSelfRef.Dispose();

            if (_weakReferenceToSelf != null)
            {
                DisposablesTracker.UnregisterDisposable(_weakReferenceToSelf);
            }
        }

        private StringName(godot_string_name nativeValueToOwn)
        {
            NativeValue = (godot_string_name.movable)nativeValueToOwn;
            _weakReferenceToSelf = DisposablesTracker.RegisterDisposable(this);
        }

        // Explicit name to make it very clear
        internal static StringName CreateTakingOwnershipOfDisposableValue(godot_string_name nativeValueToOwn)
            => new StringName(nativeValueToOwn);

        /// <summary>
        /// Constructs an empty <see cref="StringName"/>.
        /// </summary>
        public StringName()
        {
        }

        /// <summary>
        /// Constructs a <see cref="StringName"/> from the given <paramref name="name"/> string.
        /// </summary>
        /// <param name="name">String to construct the <see cref="StringName"/> from.</param>
        public StringName(string name)
        {
            if (!string.IsNullOrEmpty(name))
            {
                NativeValue = (godot_string_name.movable)NativeFuncs.godotsharp_string_name_new_from_string(name);
                _weakReferenceToSelf = DisposablesTracker.RegisterDisposable(this);
                // A StringName never changes or simplifies, so the string it was made from is what ToString() returns.
                _outputString = name;
            }
        }

        /// <summary>
        /// Converts a string to a <see cref="StringName"/>.<br/>
        /// Converting the same non-empty string again returns the same instance for as long as it is alive, so
        /// disposing the result of a conversion invalidates the other users of that instance. Use
        /// <c>new StringName(string)</c> to get an instance of your own.
        /// </summary>
        /// <param name="from">The string to convert.</param>
        public static implicit operator StringName(string from)
        {
            if (string.IsNullOrEmpty(from))
                return new StringName(from);

            if (_stringNameCache.TryGetValue(from, out WeakReference<IDisposable>? cachedReference) &&
                cachedReference.TryGetTarget(out IDisposable? cached))
            {
                return (StringName)cached;
            }

            var stringName = new StringName(from);
            if (stringName._weakReferenceToSelf is not null)
            {
                // Replace a stale entry (its target was collected or disposed) with the new instance.
                _stringNameCache.AddOrUpdate(from, stringName._weakReferenceToSelf, (_, _) => stringName._weakReferenceToSelf);
                stringName._cacheKey = from;
            }
            return stringName;
        }

        /// <summary>
        /// Converts a <see cref="StringName"/> to a string.
        /// </summary>
        /// <param name="from">The <see cref="StringName"/> to convert.</param>
        [return: NotNullIfNotNull("from")]
        public static implicit operator string?(StringName? from) => from?.ToString();

        /// <summary>
        /// Converts this <see cref="StringName"/> to a string.
        /// </summary>
        /// <returns>A string representation of this <see cref="StringName"/>.</returns>
        public override string ToString()
        {
            if (IsEmpty)
                return string.Empty;

            if (_outputString is not null)
                return _outputString;

            var src = (godot_string_name)NativeValue;
            NativeFuncs.godotsharp_string_name_as_string(out godot_string dest, src);
            using (dest)
                return _outputString = Marshaling.ConvertStringToManaged(dest);
        }

        /// <summary>
        /// Check whether this <see cref="StringName"/> is empty.
        /// </summary>
        /// <returns>If the <see cref="StringName"/> is empty.</returns>
        public bool IsEmpty => NativeValue.DangerousSelfRef.IsEmpty;

        public static bool operator ==(StringName? left, StringName? right)
        {
            if (left is null)
                return right is null;
            return left.Equals(right);
        }

        public static bool operator !=(StringName? left, StringName? right)
        {
            return !(left == right);
        }

        public bool Equals([NotNullWhen(true)] StringName? other)
        {
            if (other is null)
                return false;
            return NativeValue.DangerousSelfRef == other.NativeValue.DangerousSelfRef;
        }

        public static bool operator ==(StringName? left, in godot_string_name right)
        {
            if (left is null)
                return right.IsEmpty;
            return left.Equals(right);
        }

        public static bool operator !=(StringName? left, in godot_string_name right)
        {
            return !(left == right);
        }

        public static bool operator ==(in godot_string_name left, StringName? right)
        {
            return right == left;
        }

        public static bool operator !=(in godot_string_name left, StringName? right)
        {
            return !(right == left);
        }

        public bool Equals(in godot_string_name other)
        {
            return NativeValue.DangerousSelfRef == other;
        }

        /// <summary>
        /// Returns <see langword="true"/> if this <see cref="StringName"/> holds exactly <paramref name="other"/>.
        /// </summary>
        public bool Equals([NotNullWhen(true)] string? other)
        {
            if (other is null)
                return false;

            return ToString() == other;
        }

        public override bool Equals([NotNullWhen(true)] object? obj)
        {
            return ReferenceEquals(this, obj) || (obj is StringName other && Equals(other));
        }

        public override int GetHashCode()
        {
            return NativeValue.DangerousSelfRef.GetHashCode();
        }
    }
}
