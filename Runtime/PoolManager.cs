using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;

namespace Demondragon.PrefabPooling
{
    /// <summary>
    /// Default implementation of <see cref="IPoolManager"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Internally uses <c>UnityEngine.Pool.ObjectPool&lt;T&gt;</c> — one pool
    /// per unique prefab reference. All idle instances are parented under a
    /// shared <c>[PoolManager]</c> root <c>GameObject</c> that survives scene
    /// loads via <c>DontDestroyOnLoad</c>.
    /// </para>
    /// <para>
    /// Thread safety: this class is <b>not</b> thread-safe. All calls must be
    /// made from the Unity main thread.
    /// </para>
    /// <para>
    /// Lifetime: call <see cref="Dispose"/> when the manager is no longer needed.
    /// Dispose destroys the root GameObject and all pooled instances. After
    /// disposal every <see cref="Get{T}"/> call returns <c>null</c> with an error log.
    /// </para>
    /// <para>
    /// Creation hook: pass a callback to
    /// <see cref="PoolManager(System.Action{GameObject})"/> to run one-time setup
    /// on every instance the manager creates — dependency injection above all.
    /// It runs once per instance, never on reuse, which is the difference between
    /// paying for setup per object and paying for it per spawn.
    /// </para>
    /// </remarks>
    public class PoolManager : IPoolManager, IDisposable
    {
        private sealed class PoolEntry : IDisposable
        {
            public readonly Type PooledType;
            public readonly IDisposable Pool;
            public readonly object TypedPool;

            /// <summary>Instances lying in the pool right now — what a second release is recognised by.</summary>
            public readonly HashSet<MonoBehaviour> Idle;

            public PoolEntry(Type pooledType, IDisposable pool, object typedPool, HashSet<MonoBehaviour> idle)
            {
                PooledType = pooledType;
                Pool = pool;
                TypedPool = typedPool;
                Idle = idle;
            }

            public void Dispose() => Pool.Dispose();
        }

        private readonly Dictionary<GameObject, PoolEntry> _pools = new();
        private readonly Action<GameObject> _onInstanceCreated;
        private Transform _poolRoot;
        private bool _disposed;

        /// <summary>
        /// Creates a manager with no creation hook.
        /// </summary>
        public PoolManager() : this(null)
        {
        }

        /// <summary>
        /// Creates a manager that runs <paramref name="onInstanceCreated"/> on every
        /// instance it creates.
        /// </summary>
        /// <param name="onInstanceCreated">
        /// Called once per created instance, immediately after instantiation and before
        /// <see cref="IPoolable{T}.SetPoolData"/> and <see cref="IPoolable{T}.OnSpawned"/>,
        /// so the instance is fully set up before anything can use it. Never called when an
        /// instance is reused. Pass <c>null</c> for no hook.
        /// <para>
        /// Typically dependency injection: <c>go =&gt; Injector.Inject(go, container)</c>.
        /// The callback is intentionally not wrapped in a try/catch — an exception propagates
        /// to whoever called <see cref="Get{T}"/> or <see cref="Prewarm{T}"/>, because an
        /// object that failed its setup is worse than a loud failure.
        /// </para>
        /// </param>
        public PoolManager(Action<GameObject> onInstanceCreated)
        {
            _onInstanceCreated = onInstanceCreated;

            var rootGo = new GameObject("[PoolManager]");
            _poolRoot = rootGo.transform;
            if (Application.isPlaying)
                UnityEngine.Object.DontDestroyOnLoad(rootGo);
        }

        public T Get<T>(GameObject prefab, PoolConfig config = default) where T : MonoBehaviour, IPoolable<T>
        {
            if (_disposed)
            {
                Debug.LogError("[PoolManager] Cannot get from disposed PoolManager");
                return null;
            }

            if (prefab == null)
            {
                Debug.LogError("[PoolManager] Prefab is null");
                return null;
            }

            if (_pools.TryGetValue(prefab, out var entry))
            {
                if (entry.PooledType != typeof(T))
                {
                    Debug.LogError($"[PoolManager] Type mismatch for prefab '{prefab.name}': pool holds {entry.PooledType.Name}, requested {typeof(T).Name}");
                    return null;
                }

                return ((ObjectPool<T>)entry.TypedPool).Get();
            }

            var resolvedConfig = config.MaxSize == 0 ? PoolConfig.Default : config;
            entry = CreateEntry<T>(prefab, resolvedConfig);
            _pools[prefab] = entry;
            return ((ObjectPool<T>)entry.TypedPool).Get();
        }

        public void Prewarm<T>(GameObject prefab, int count, PoolConfig config = default) where T : MonoBehaviour, IPoolable<T>
        {
            if (_disposed || prefab == null || count <= 0) return;

            var resolvedConfig = config.MaxSize == 0 ? PoolConfig.Default : config;

            if (!_pools.TryGetValue(prefab, out var entry))
            {
                entry = CreateEntry<T>(prefab, resolvedConfig);
                _pools[prefab] = entry;
            }
            else if (entry.PooledType != typeof(T))
            {
                Debug.LogError($"[PoolManager] Type mismatch during Prewarm for prefab '{prefab.name}'");
                return;
            }

            var typedPool = (ObjectPool<T>)entry.TypedPool;
            var buffer = new T[count];
            for (int i = 0; i < count; i++)
                buffer[i] = typedPool.Get();
            for (int i = 0; i < count; i++)
                typedPool.Release(buffer[i]);
        }

        private PoolEntry CreateEntry<T>(GameObject prefab, PoolConfig config) where T : MonoBehaviour, IPoolable<T>
        {
            var idle = new HashSet<MonoBehaviour>();
            var pool = new ObjectPool<T>(
                createFunc: () => CreateInstance<T>(prefab),
                actionOnGet: instance =>
                {
                    // Before OnSpawned, which is allowed to release the instance straight away.
                    idle.Remove(instance);
                    instance.OnSpawned();
                },
                actionOnRelease: instance =>
                {
                    // Before OnDespawned, so a Release called from inside it is already the second one.
                    idle.Add(instance);
                    instance.transform.SetParent(_poolRoot);
                    instance.OnDespawned();
                },
                actionOnDestroy: instance =>
                {
                    idle.Remove(instance);
                    if (instance != null && instance.gameObject != null)
                    {
                        if (Application.isPlaying)
                            UnityEngine.Object.Destroy(instance.gameObject);
                        else
                            UnityEngine.Object.DestroyImmediate(instance.gameObject);
                    }
                },
                // Release checks `idle` itself: Unity's check throws and scans the whole pool.
                collectionCheck: false,
                defaultCapacity: config.DefaultCapacity,
                maxSize: config.MaxSize
            );
            return new PoolEntry(typeof(T), pool, pool, idle);
        }

        private T CreateInstance<T>(GameObject prefab) where T : MonoBehaviour, IPoolable<T>
        {
            var go = UnityEngine.Object.Instantiate(prefab, _poolRoot);

            if (!go.TryGetComponent<T>(out var instance))
            {
                instance = go.AddComponent<T>();
                Debug.LogWarning($"[PoolManager] Prefab '{prefab.name}' does not have component {typeof(T).Name}. Adding it dynamically.");
            }

            // Before SetPoolData and before the first OnSpawned: whatever the owner needs to hand this
            // instance — dependencies, most often — it gets while nothing else has touched it yet.
            _onInstanceCreated?.Invoke(go);

            instance.SetPoolData(this, prefab);
            return instance;
        }

        public void Release<T>(GameObject prefab, T instance) where T : MonoBehaviour, IPoolable<T>
        {
            if (_disposed)
            {
                if (instance != null && instance.gameObject != null)
                    UnityEngine.Object.Destroy(instance.gameObject);
                return;
            }

            if (instance == null) return;

            if (prefab != null && _pools.TryGetValue(prefab, out var entry))
            {
                var typedPool = (ObjectPool<T>)entry.TypedPool;
                if (entry.Idle.Contains(instance))
                {
                    Debug.LogWarning($"[PoolManager] '{instance.name}' was released twice; the second release is ignored.", instance);
                    return;
                }

                typedPool.Release(instance);
            }
            else
            {
                if (instance.gameObject != null)
                    UnityEngine.Object.Destroy(instance.gameObject);
            }
        }

        public void Clear(GameObject prefab)
        {
            if (prefab == null) return;

            if (_pools.TryGetValue(prefab, out var entry))
            {
                entry.Dispose();
                _pools.Remove(prefab);
            }
        }

        public void ClearAll()
        {
            foreach (var entry in _pools.Values)
                entry.Dispose();
            _pools.Clear();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            ClearAll();

            if (_poolRoot != null)
            {
                if (Application.isPlaying)
                    UnityEngine.Object.Destroy(_poolRoot.gameObject);
                else
                    UnityEngine.Object.DestroyImmediate(_poolRoot.gameObject);
                _poolRoot = null;
            }
        }
    }
}
