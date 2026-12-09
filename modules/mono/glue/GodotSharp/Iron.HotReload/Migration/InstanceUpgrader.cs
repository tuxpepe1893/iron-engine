// Portions Copyright (c) 2025 Facepunch Studios Ltd. MIT License.
// Derived from Facepunch/sbox-public engine/Sandbox.Hotload/InstanceUpgrader.cs @ d8a8c6ce.
// Adapted for Iron Engine: no Mono.Cecil accessors, failures propagate as ReloadRejectedException with a path.

using System.Reflection;

namespace Iron.HotReload;

public sealed partial class Hotload
{
    /// <summary>
    /// Implement to customize how instances of some types are carried into the new assemblies. Upgraders are
    /// ordered by <see cref="UpgraderGroupAttribute"/>, <see cref="AttemptBeforeAttribute"/> and
    /// <see cref="AttemptAfterAttribute"/>; derive from <see cref="InstanceUpgrader"/> rather than implementing
    /// this directly. The old graph must never be modified.
    /// </summary>
    public interface IInstanceUpgrader
    {
        public bool IsInitialized { get; }
        public void Initialize(Hotload hotload);
        public void HotloadStart();
        public void HotloadComplete();
        public void ClearCache();
        public bool ShouldProcessType(Type type);
        public bool TryCreateNewInstance(object oldInstance, out object? newInstance);
        public bool TryUpgradeInstance(object oldInstance, object newInstance);
    }

    public interface IInstanceProcessor
    {
        public int ProcessInstance(object oldInstance, object newInstance);
    }

    public abstract partial class InstanceUpgrader : IInstanceUpgrader, IInstanceProcessor
    {
        private Hotload _hotload = null!;

        protected Hotload Hotload => _hotload;
        protected DefaultUpgrader DefaultUpgrader { get; private set; } = null!;
        protected CachedUpgrader CachedUpgrader { get; private set; } = null!;

        public bool IsInitialized => _hotload != null;
        public bool TracePaths => _hotload.TracePaths;
        public bool Strict => _hotload.Options.Strict;

        public ReferencePath? CurrentPath
        {
            get => _hotload.CurrentPath;
            set => _hotload.CurrentPath = value;
        }

        public FieldInfo? CurrentSrcField
        {
            get => _hotload.CurrentSrcField;
            set => _hotload.CurrentSrcField = value;
        }

        public FieldInfo? CurrentDstField
        {
            get => _hotload.CurrentDstField;
            set => _hotload.CurrentDstField = value;
        }

        void IInstanceUpgrader.Initialize(Hotload hotload)
        {
            _hotload = hotload;
            DefaultUpgrader = hotload.GetUpgrader<DefaultUpgrader>();
            CachedUpgrader = hotload.GetUpgrader<CachedUpgrader>();
            OnInitialize();
        }

        void IInstanceUpgrader.HotloadStart() => OnHotloadStart();
        void IInstanceUpgrader.HotloadComplete() => OnHotloadComplete();
        void IInstanceUpgrader.ClearCache() => OnClearCache();

        /// <summary>The assemblies being replaced and what replaces them (null: unloaded).</summary>
        protected IReadOnlyDictionary<Assembly, Assembly> Swaps => _hotload.Swaps;

        protected TUpgrader GetUpgrader<TUpgrader>() where TUpgrader : IInstanceUpgrader => _hotload.GetUpgrader<TUpgrader>();

        protected TUpgrader? GetUpgraderOrDefault<TUpgrader>() where TUpgrader : class, IInstanceUpgrader
            => _hotload.TryGetUpgrader<TUpgrader>(out var upgrader) ? upgrader : null;

        protected bool TryGetUpgrader<TUpgrader>(out TUpgrader? upgrader) where TUpgrader : class, IInstanceUpgrader
            => _hotload.TryGetUpgrader(out upgrader);

        protected bool IsAssemblyIgnored(Assembly asm) => _hotload.IsAssemblyIgnored(asm);

        /// <summary>The replacement for a type of a swapped assembly; null if it was removed.</summary>
        protected Type? GetNewType(Type oldType) => _hotload.GetNewType(oldType);

        /// <summary>
        /// Returns the candidate for an old object. The result is cached, so the same object always maps to the same
        /// candidate; its fields may only be populated later in the migration.
        /// </summary>
        protected object? GetNewInstance(object? oldInstance) => _hotload.GetNewInstance(oldInstance);

        protected T? GetNewInstance<T>(T? oldInstance) where T : class => (T?)_hotload.GetNewInstance(oldInstance);

        protected void AddCachedInstance(object oldInstance, object newInstance) => CachedUpgrader.AddCachedInstance(oldInstance, newInstance);

        protected void SuppressFinalize(object oldInstance, object newInstance)
        {
            // Candidates are detached; the outgoing instance keeps its finalizer until the reload commits.
        }

        protected bool TryGetDefaultValue(FieldInfo field, out object? value) => _hotload.TryGetDefaultValue(field, out value);

        protected bool IsSwappedType(Type type) => _hotload.IsSwappedType(type);
        protected bool AreEquivalentTypes(Type oldType, Type newType) => _hotload.AreEquivalentTypes(oldType, newType);
        protected bool AreEqualTypes(Type a, Type b) => _hotload.AreEqualTypes(a, b);

        protected MethodBase? FindScopeMethod(Type declaringType, int scopeMethodOrdinal) => _hotload.FindScopeMethod(declaringType, null, scopeMethodOrdinal);
        protected MethodBase? FindScopeMethod(Type declaringType, string? scopeMethodName, int scopeMethodOrdinal) => _hotload.FindScopeMethod(declaringType, scopeMethodName, scopeMethodOrdinal);
        protected int GetScopeMethodOrdinal(MethodBase scopeMethod) => _hotload.GetScopeMethodOrdinal(scopeMethod);

        protected void Log(HotloadEntryType type, FormattableString message, MemberInfo? member = null) => _hotload.Log(type, message, member);
        protected void Log(Exception exception, FormattableString? message = null, MemberInfo? member = null) => _hotload.Log(exception, message, member);

        /// <summary>Strict migrations reject the reload here; lenient ones warn and let the caller carry on.</summary>
        protected void Discard(string reason, MemberInfo? member = null) => _hotload.Discard(reason, member);

        /// <summary>Always rejects the reload, with the path to the instance being processed.</summary>
        protected ReloadRejectedException Reject(string reason) => _hotload.Reject(reason);

        protected virtual void OnInitialize() { }
        protected virtual void OnHotloadStart() { }
        protected virtual void OnHotloadComplete() { }
        protected virtual void OnClearCache() { }

        public abstract bool ShouldProcessType(Type type);

        public bool TryCreateNewInstance(object oldInstance, out object? newInstance)
        {
            if (!OnTryCreateNewInstance(oldInstance, out newInstance))
                return false;
            OnTryUpgradeInstance(oldInstance, newInstance!, false);
            return true;
        }

        public bool TryUpgradeInstance(object oldInstance, object newInstance)
        {
            // The new instance was created elsewhere (a readonly static's initializer, say), so upgraders can only
            // treat it as the upgraded form of the old instance if it has exactly the type that replaces the old one.
            if (newInstance.GetType() != GetNewType(oldInstance.GetType()))
                return false;

            return OnTryUpgradeInstance(oldInstance, newInstance, true);
        }

        protected void ScheduleProcessInstance(object oldInstance, object newInstance) => _hotload.ScheduleInstanceTask(this, oldInstance, newInstance);
        protected void ScheduleLateProcessInstance(object oldInstance, object newInstance) => _hotload.ScheduleLateInstanceTask(this, oldInstance, newInstance);

        /// <summary>
        /// If this upgrader supports <paramref name="oldInstance"/>, assigns the object that replaces it. The inner
        /// state need not be copied here, only an empty instance created; it is populated by
        /// <see cref="OnProcessInstance"/>. Return the old instance itself if no replacement is needed.
        /// </summary>
        protected abstract bool OnTryCreateNewInstance(object oldInstance, out object? newInstance);

        /// <summary>
        /// Called right after <see cref="OnTryCreateNewInstance"/> returned true, or for an instance that was created
        /// elsewhere (such as the value a readonly static received from the new assembly). Schedules the work that
        /// copies the state across, and registers the cache entry.
        /// </summary>
        protected abstract bool OnTryUpgradeInstance(object oldInstance, object newInstance, bool createdElsewhere);

        public int ProcessInstance(object oldInstance, object newInstance)
        {
            try
            {
                return OnProcessInstance(oldInstance, newInstance);
            }
            catch (ReloadRejectedException)
            {
                throw;
            }
            catch (Exception e)
            {
                throw _hotload.Reject($"{oldInstance.GetType().ToSimpleString()} could not be migrated: {e.GetBaseException().Message}");
            }
        }

        /// <summary>
        /// Populates a candidate created by this upgrader. Discover referenced instances with
        /// <see cref="GetNewInstance(object)"/>.
        /// </summary>
        /// <returns>Roughly how many instances were processed; only used for statistics.</returns>
        protected virtual int OnProcessInstance(object oldInstance, object newInstance) => 1;
    }
}
