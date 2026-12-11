using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FRFrame
{
    public sealed class GameObjectPoolModule
    {
        private readonly Dictionary<ResourceKey, GameObjectPoolBucket> _buckets = new Dictionary<ResourceKey, GameObjectPoolBucket>();
        private readonly Dictionary<ResourceKey, GameObjectPoolOptions> _options = new Dictionary<ResourceKey, GameObjectPoolOptions>();
        private Transform _root;
        private int _defaultMaxInactiveCount;

        public bool EnableDuplicateReleaseCheck { get; set; } = true;

        public bool ContainsBucket(ResourceKey key) => _buckets.ContainsKey(key);
        public void SetRoot(Transform root) => _root = root;
        public void SetDefaultMaxInactiveCount(int count) => _defaultMaxInactiveCount = Mathf.Max(0, count);
        public void SetOptions(ResourceKey key, GameObjectPoolOptions options) => _options[key] = options ?? new GameObjectPoolOptions();
        public GameObjectPoolOptions GetOptions(ResourceKey key) => _options.TryGetValue(key, out var options) ? options : null;

        public int GetMaxInactiveCount(ResourceKey key)
        {
            var options = GetOptions(key);
            if (options == null || options.UseGlobalDefaultMaxInactiveCount)
                return _defaultMaxInactiveCount;
            return Mathf.Max(0, options.MaxInactiveCount);
        }

        public GameObjectPoolBucket GetOrCreateBucket(ResourceKey key, string location)
        {
            if (_buckets.TryGetValue(key, out var bucket))
                return bucket;

            bucket = new GameObjectPoolBucket { ResourceKey = key, Location = location };
            if (_root != null)
            {
                var go = new GameObject($"Pool_{location}");
                go.transform.SetParent(_root, false);
                bucket.Root = go.transform;
            }

            _buckets.Add(key, bucket);
            return bucket;
        }

        public GameObject TryGet(ResourceKey key)
        {
            if (!_buckets.TryGetValue(key, out var bucket))
                return null;

            while (bucket.InactiveStack.Count > 0)
            {
                var obj = bucket.InactiveStack.Pop();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                bucket.InactiveSet.Remove(obj);
#endif
                if (obj == null)
                    continue;

                if (obj.transform.parent == bucket.Root)
                    obj.transform.SetParent(null, false);

                obj.SetActive(true);
                InvokeSpawn(obj);
                return obj;
            }

            return null;
        }

        /// <summary>Spawns an already loaded prefab through the existing bucket/lifecycle protocol.
        /// Direct-reference Gameplay VFX/spatial sources use this path without duplicating a pool or
        /// skipping IPoolSpawnHandler on the first instance.</summary>
        public GameObject GetOrCreate(ResourceKey key, string location, GameObject prefab)
        {
            if (prefab == null) throw new System.ArgumentNullException(nameof(prefab));
            var instance = TryGet(key);
            if (instance != null) return instance;
            GetOrCreateBucket(key, location);
            instance = Object.Instantiate(prefab);
            try { InvokeSpawn(instance); return instance; }
            catch (Exception error) { DestroyAfterFailure(instance, error); throw; }
        }

        public void Release(ResourceKey key, string location, GameObject instance)
        {
            if (instance == null) return;

            var bucket = GetOrCreateBucket(key, location);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (EnableDuplicateReleaseCheck && bucket.InactiveSet.Contains(instance))
            {
                FRLog.Warning($"GameObjectPool duplicate release ignored : {key}");
                return;
            }
#endif

            int maxInactiveCount = GetMaxInactiveCount(key);
            if (maxInactiveCount > 0 && bucket.InactiveStack.Count >= maxInactiveCount)
            {
                DestroyPooledObject(instance);
                return;
            }

            try
            {
                InvokeRecycle(instance);
                ApplyReleaseTransform(key, instance.transform);
                instance.SetActive(false);
                if (bucket.Root != null)
                    instance.transform.SetParent(bucket.Root, false);
            }
            catch (Exception error)
            {
                DestroyAfterFailure(instance, error);
                throw;
            }

            bucket.InactiveStack.Push(instance);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            bucket.InactiveSet.Add(instance);
#endif
        }

        public int Clear(ResourceKey key)
        {
            List<Exception> failures = null;
            int destroyed = ClearBucket(key, ref failures);
            ThrowFailures(failures);
            return destroyed;
        }

        public int ClearPackage(string packageName)
        {
            var pendingRemove = new List<ResourceKey>();
            foreach (var pair in _buckets)
            {
                if (pair.Key.PackageName == packageName)
                    pendingRemove.Add(pair.Key);
            }

            return ClearBuckets(pendingRemove, false);
        }

        public int ClearAll() => ClearBuckets(new List<ResourceKey>(_buckets.Keys), true);

        private int ClearBuckets(List<ResourceKey> keys, bool clearAllOptions)
        {
            List<Exception> failures = null;
            int destroyed = 0;
            foreach (var key in keys) destroyed += ClearBucket(key, ref failures);
            if (clearAllOptions && _buckets.Count == 0) _options.Clear();
            ThrowFailures(failures);
            return destroyed;
        }

        private int ClearBucket(ResourceKey key, ref List<Exception> failures)
        {
            if (!_buckets.TryGetValue(key, out var bucket)) return 0;
            int destroyed = DrainBucket(bucket, int.MaxValue, ref failures);
            if (bucket.InactiveStack.Count == 0 && TryDestroyObject(bucket.Root ? bucket.Root.gameObject : null, ref failures))
            {
                _buckets.Remove(key);
                _options.Remove(key);
            }
            return destroyed;
        }

        public int Trim(int maxRemoveCount = 0, string packageName = null) => TrimCore(maxRemoveCount, packageName, null);

        private int TrimCore(int maxRemoveCount, string packageName, Action<GameObject> destroyObject)
        {
            List<Exception> failures = null;
            int limit = maxRemoveCount <= 0 ? int.MaxValue : maxRemoveCount;
            int destroyed = 0;
            foreach (var key in new List<ResourceKey>(_buckets.Keys))
            {
                if (destroyed == limit) break;
                if (!string.IsNullOrEmpty(packageName) && key.PackageName != packageName) continue;
                if (_buckets.TryGetValue(key, out var bucket))
                    destroyed += DrainBucket(bucket, limit - destroyed, ref failures, destroyObject);
            }
            ThrowFailures(failures);
            return destroyed;
        }

        public int GetTotalInactiveCount()
        {
            int count = 0;
            foreach (var pair in _buckets)
                count += pair.Value.CountInactive;
            return count;
        }

        public int GetBucketCount() => _buckets.Count;
        public int GetInactiveCount(ResourceKey key) => _buckets.TryGetValue(key, out var bucket) ? bucket.CountInactive : 0;

        public int GetBucketCount(string packageName)
        {
            int count = 0;
            foreach (var pair in _buckets)
                if (pair.Key.PackageName == packageName) count++;
            return count;
        }

        public int GetInactiveCountByPackage(string packageName)
        {
            int count = 0;
            foreach (var pair in _buckets)
                if (pair.Key.PackageName == packageName) count += pair.Value.CountInactive;
            return count;
        }

        public IReadOnlyList<GameObjectPoolBucketSnapshot> GetBucketSnapshots(string packageName = null)
        {
            var snapshots = new List<GameObjectPoolBucketSnapshot>();
            foreach (var pair in _buckets)
            {
                if (!string.IsNullOrEmpty(packageName) && pair.Key.PackageName != packageName)
                    continue;
                var bucket = pair.Value;
                snapshots.Add(new GameObjectPoolBucketSnapshot
                {
                    Key = pair.Key,
                    PackageName = pair.Key.PackageName,
                    Location = bucket.Location,
                    InactiveCount = bucket.CountInactive,
                    MaxInactiveCount = GetMaxInactiveCount(pair.Key),
                    RootExists = bucket.Root != null,
                    Warning = bucket.Root == null ? "RootMissing" : null
                });
            }
            return snapshots;
        }

        public IReadOnlyList<GameObjectPoolPackageSnapshot> GetPackageSnapshots()
        {
            var map = new Dictionary<string, GameObjectPoolPackageSnapshot>();
            foreach (var pair in _buckets)
            {
                string packageName = pair.Key.PackageName;
                if (!map.TryGetValue(packageName, out var snapshot))
                {
                    snapshot = new GameObjectPoolPackageSnapshot { PackageName = packageName };
                    map.Add(packageName, snapshot);
                }
                snapshot.BucketCount++;
                snapshot.InactiveCount += pair.Value.CountInactive;
            }
            return new List<GameObjectPoolPackageSnapshot>(map.Values);
        }

        private int DrainBucket(GameObjectPoolBucket bucket, int limit, ref List<Exception> failures, Action<GameObject> destroyObject = null)
        {
            int destroyed = 0;
            List<GameObject> remaining = null;
            while (bucket.InactiveStack.Count > 0 && destroyed < limit)
            {
                var obj = bucket.InactiveStack.Pop();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                bucket.InactiveSet.Remove(obj);
#endif
                if (!obj) continue;
                if (DestroyPooledObject(obj, ref failures, destroyObject)) destroyed++;
                else (remaining ??= new List<GameObject>()).Add(obj);
            }
            if (remaining != null)
                for (int i = remaining.Count - 1; i >= 0; i--)
                {
                    var obj = remaining[i];
                    bucket.InactiveStack.Push(obj);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    bucket.InactiveSet.Add(obj);
#endif
                }
            return destroyed;
        }

        private void ApplyReleaseTransform(ResourceKey key, Transform target)
        {
            var options = GetOptions(key);
            if (options == null || !options.ResetTransformOnRelease)
                return;
            if (options.ResetLocalPosition) target.localPosition = options.DefaultLocalPosition;
            if (options.ResetLocalRotation) target.localRotation = options.DefaultLocalRotation;
            if (options.ResetLocalScale) target.localScale = options.DefaultLocalScale;
        }

        private static void DestroyAfterFailure(GameObject obj, Exception error)
        {
            var failures = new List<Exception> { error };
            DestroyPooledObject(obj, ref failures);
            ThrowFailures(failures);
        }

        private static void DestroyPooledObject(GameObject obj)
        {
            List<Exception> failures = null;
            DestroyPooledObject(obj, ref failures);
            ThrowFailures(failures);
        }

        private static bool DestroyPooledObject(GameObject obj, ref List<Exception> failures, Action<GameObject> destroyObject = null)
        {
            if (!obj) return true;
            try
            {
                foreach (var handler in obj.GetComponentsInChildren<IPoolDestroyHandler>(true))
                {
                    try { handler.OnDestroyFromPool(); }
                    catch (Exception error) { (failures ??= new List<Exception>()).Add(error); }
                }
            }
            catch (Exception error) { (failures ??= new List<Exception>()).Add(error); }
            return TryDestroyObject(obj, ref failures, destroyObject);
        }

        private static bool TryDestroyObject(GameObject obj, ref List<Exception> failures, Action<GameObject> destroyObject = null)
        {
            if (!obj) return true;
            try { obj.SetActive(false); }
            catch (Exception error) { (failures ??= new List<Exception>()).Add(error); }
            try
            {
                if (destroyObject != null) destroyObject(obj);
                else if (Application.isPlaying) Object.Destroy(obj);
                else Object.DestroyImmediate(obj);
                if (!Application.isPlaying && obj)
                    throw new InvalidOperationException($"Unity did not destroy pooled object '{obj.name}'.");
                return true;
            }
            catch (Exception error)
            {
                (failures ??= new List<Exception>()).Add(error);
                return false;
            }
        }

        private static void ThrowFailures(List<Exception> failures)
        {
            if (failures?.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
            if (failures != null) throw new AggregateException(failures);
        }

        private static void InvokeSpawn(GameObject obj)
        {
            var handlers = obj.GetComponentsInChildren<IPoolSpawnHandler>(true);
            for (int i = 0; i < handlers.Length; i++) handlers[i].OnSpawnFromPool();
        }

        private static void InvokeRecycle(GameObject obj)
        {
            var handlers = obj.GetComponentsInChildren<IPoolRecycleHandler>(true);
            for (int i = 0; i < handlers.Length; i++) handlers[i].OnRecycleToPool();
        }

    }
}
