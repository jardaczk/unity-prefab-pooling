# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.1.2] - 2026-12-31

### Fixed
- Releasing an instance that is already in the pool is ignored and logs a warning. Before, it entered the
  pool twice and two later `Get` calls returned the same object.

## [1.1.1] - 2026-12-31

### Changed
- Tests only: `LastDespawnToken` in the test poolable is a property, which silences a Unity 6.7 analyzer warning.

## [1.1.0] - 2026-08-26

### Added
- `PoolManager(Action<GameObject> onInstanceCreated)` — a creation hook that runs once per created
  instance, immediately after instantiation and before `SetPoolData` and `OnSpawned`. It is never
  called on reuse, which is what lets an owner do one-time setup — dependency injection above all —
  without paying for it on every spawn. The callback is not wrapped in a try/catch: an exception
  propagates to the caller of `Get` / `Prewarm`, because a half-built pooled object is worse than a
  loud failure.
- Seven EditMode tests covering the hook (invoked on create, skipped on reuse, ordering against
  `OnSpawned` and `SetPoolData`, per-instance during `Prewarm`, exception propagation, and the
  parameterless constructor still working).

## [1.0.0] - 2025-01-01

### Added
- `IPoolManager` / `PoolManager` — central pool manager with per-prefab `ObjectPool<T>`.
- `IPoolable<T>` / `Poolable<T>` — CRTP base class with `OnSpawned`, `OnDespawned`, and `Release`.
- `PoolConfig` — immutable capacity config struct with `PoolConfig.Default` (10 / 100).
- `DespawnToken` — `CancellationToken` refreshed on every spawn, cancelled on every despawn.
- `Prewarm<T>` — pre-populates a pool during a loading screen.
- EditMode test suite (29 tests) covering all public API paths.
