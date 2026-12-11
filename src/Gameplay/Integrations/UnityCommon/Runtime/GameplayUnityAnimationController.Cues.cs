using System;
using System.Collections.Generic;
using System.Globalization;
using FRFrame.Gameplay.Standard;
using UnityEngine;

namespace FRFrame.Gameplay.Unity
{
    public sealed partial class GameplayUnityAnimationController
    {
        private readonly List<CueLease> _cues=new List<CueLease>();
        private readonly Queue<(GameplayPresentationCueDefinition Definition, Vector3 Point, Transform Parent,
            Vector3? End, bool Mirror, GameplayEffectApplicationContext Application, GameplayUnityAnimationController Target)> _committedEffectCues = new();
        private GameObjectPoolModule _ownedPool;
        private AudioManager _ownedAudio;
        /// <summary>Optional existing application services. When absent, standalone Labs instantiate
        /// the same FRFrame modules and dispose only those local modules, never a second implementation.</summary>
        public GameObjectPoolModule CuePool {get;set;}
        public AudioManager CueAudio {get;set;}
        /// <summary>Optional camera layer for spawned cue and status views in a scoped viewport.</summary>
        public int? ViewRenderLayer {get;set;}
        /// <summary>Optional host mapping for the visible model's mirror state, for example a SpriteRenderer
        /// flipped without changing its transform. The default preserves the subject's signed X scale.</summary>
        public Func<bool> ResolveCueMirror { get; set; }
        private bool IsCueMirrored => ResolveCueMirror?.Invoke() ?? Subject.transform.localScale.x < 0;
        public int ActiveCueCount=>_cues.Count;
        internal GameObjectPoolModule SpatialViewPool=>CuePool??(_ownedPool??(_ownedPool=new GameObjectPoolModule()));

        private static void ReleasePresentationView(GameObjectPoolModule pool, ResourceKey key, string location, GameObject view)
        {
            try { pool.Release(key, location, view); }
            catch
            {
                // A recycle handler can throw before the pool accepts the view.
                if (view)
                {
                    view.SetActive(false);
                    if (Application.isPlaying) UnityEngine.Object.Destroy(view);
                    else UnityEngine.Object.DestroyImmediate(view);
                }
                throw;
            }
        }

        /// <summary>Primes the same direct-reference pool used by authored cues and spatial views.</summary>
        public void WarmPresentationPrefab(GameObject prefab)
        {
            var pool=SpatialViewPool;
            var key=new ResourceKey("Gameplay.DirectPrefab",prefab.GetInstanceID().ToString(CultureInfo.InvariantCulture));
            var view=pool.GetOrCreate(key,prefab.name,prefab);
            pool.Release(key,prefab.name,view);
        }

        /// <summary>Initializes the direct audio service before the first authored cue needs it.</summary>
        public void WarmPresentationAudio()
        {
            if(CueAudio!=null||_ownedAudio!=null)return;
            _ownedAudio=new AudioManager();
            _ownedAudio.InitializeDirectPlayback();
        }

        private void ApplyViewRenderLayer(GameObject view)
        {
            if (ViewRenderLayer is not int layer) return;
            foreach (var child in view.GetComponentsInChildren<Transform>(true)) child.gameObject.layer = layer;
        }
        public bool TryPlayCue(GameplayPresentationCueDefinition definition,GameplayContext context)
        {
            if(_disposed||Actor.IsDisposed||Subject==null||!GameplayStandardActivation.TryFindGrant(Actor,context,out var grant))return false;
            Actor.TryReadPresentationCallback(context, out var segment);
            return PlayResolvedCue(definition, context, segment, grant);
        }

        internal bool TryPlayCallbackCue(GameplayPresentationCueDefinition definition, GameplayContext context, GameplayPoint? segment)
        {
            if (_disposed || Actor.IsDisposed || Subject == null) return false;
            return PlayResolvedCue(definition, context, segment, default);
        }

        private bool PlayResolvedCue(GameplayPresentationCueDefinition definition, GameplayContext context,
            GameplayPoint? segment, GameplayAbilityHandle grant)
        {
            if (!TryResolveCuePose(definition, context, Actor, segment, out var point, out var parent, out var end, out var target)) return false;
            var application = definition.RecycleWhenParticlesFinish && definition.Intensity == null ? null : PresentationValueContext(context);
            float duration = definition.RecycleWhenParticlesFinish ? 0 : CueDuration(definition, application);
            return PlayCueAt(definition, point, parent, end, duration, definition.MirrorFacing && IsCueMirrored,
                CueIntensity(definition, application), grant, target);
        }

        internal bool TryQueueEffectCue(GameplayPresentationCueDefinition definition, GameplayContext context, GameplayEffectLifecycleEvent lifecycle)
        {
            if (_disposed || Subject == null || Actor.IsDisposed || !lifecycle.IsExecuting ||
                !ReferenceEquals(lifecycle.Application.Target, Actor) || context.TargetData.PrimaryTargetId != Actor.Id) return false;
            Actor.World.TryGetActor(lifecycle.Application.Context.InstigatorId, out var instigator);
            if (!TryResolveCuePose(definition, context, instigator, null, out var point, out var parent, out var end, out var target)) return false;
            var source = instigator?.Presentation as GameplayUnityAnimationController ?? this;
            bool mirror = definition.MirrorFacing && source.Subject && source.IsCueMirrored;
            _committedEffectCues.Enqueue((definition, point, parent, end, mirror, lifecycle.Application, target));
            return true;
        }

        private void PlayCommittedEffectCues()
        {
            while (_committedEffectCues.TryDequeue(out var cue))
            {
                try
                {
                    float duration = cue.Definition.RecycleWhenParticlesFinish ? 0 : CueDuration(cue.Definition, cue.Application);
                    if (!PlayCueAt(cue.Definition, cue.Point, cue.Parent, cue.End, duration, cue.Mirror,
                        CueIntensity(cue.Definition, cue.Application), tintTarget: cue.Target))
                        Actor.RecordSkillTrace(new GameplaySkillTraceRecord(Actor.Id, cue.Application.Context, default,
                            GameplaySkillTraceStage.ActionRejected, "EffectCue", detail: "效果表现的渲染目标不再可用。"));
                }
                catch (Exception error) { Debug.LogException(error, Subject); }
            }
        }

        private static float CueDuration(GameplayPresentationCueDefinition definition, GameplayEffectApplicationContext application)
        {
            float duration = GameplayValueEvaluator.Evaluate(definition.Duration, application);
            if (!float.IsFinite(duration) || duration <= 0) throw new ArithmeticException("Cue duration must be positive.");
            return duration;
        }

        private static float CueIntensity(GameplayPresentationCueDefinition definition, GameplayEffectApplicationContext application) =>
            definition.Intensity == null ? 1 : Mathf.Max(0, GameplayValueEvaluator.Evaluate(definition.Intensity, application));

        private bool TryResolveCuePose(GameplayPresentationCueDefinition definition, GameplayContext context,
            GameplayStandardActor owner, GameplayPoint? segment, out Vector3 point, out Transform parent, out Vector3? end,
            out GameplayUnityAnimationController visual)
        {
            point=default;parent=null;end=null;visual=null;
            bool tint = definition.Kind == GameplayPresentationCueAsset.CueKind.Tint;
            if (tint && definition.Origin is not (GameplayPresentationCueAsset.PositionSource.Owner or GameplayPresentationCueAsset.PositionSource.PrimaryTarget)) return false;
            if (definition.Origin == GameplayPresentationCueAsset.PositionSource.CallbackSegment ||
                definition.Origin == GameplayPresentationCueAsset.PositionSource.TargetToOwner)
            {
                if (!context.TargetData.HasPoint) return false;
                var hit = context.TargetData.Point;
                if (definition.Origin == GameplayPresentationCueAsset.PositionSource.CallbackSegment)
                {
                    if (!segment.HasValue) return false;
                    point = ToVector(segment.Value); end = ToVector(hit);
                }
                else
                {
                    if (owner == null) return false;
                    point = ToVector(hit); end = ToVector(owner.Position);
                }
                return (end.Value - point).sqrMagnitude > .000001f;
            }
            if(definition.Origin==GameplayPresentationCueAsset.PositionSource.ContextPoint)
            {if(!context.TargetData.HasPoint)return false;var p=context.TargetData.Point;point=new Vector3(p.X,p.Y,p.Z);}
            else
            {
                var target=owner;
                if(definition.Origin==GameplayPresentationCueAsset.PositionSource.PrimaryTarget)Actor.World.TryGetActor(context.TargetData.PrimaryTargetId,out target);
                if(target==null)return false;
                var p=target.Position;point=new Vector3(p.X,p.Y,p.Z);
                visual=target.Presentation as GameplayUnityAnimationController;
                parent=visual?.Subject?.transform;
                if(parent!=null&&!string.IsNullOrEmpty(definition.Binding))
                {
                    var binding=parent.Find(definition.Binding);
                    if (tint && !binding) return false;
                    parent=binding??parent;point=parent.position;
                }
            }
            return true;
        }
        private static Vector3 ToVector(GameplayPoint point) => new Vector3(point.X, point.Y, point.Z);

        private bool PlayCueAt(GameplayPresentationCueDefinition definition, Vector3 point, Transform parent, Vector3? end,
            float duration, bool mirror, float intensity, GameplayAbilityHandle grant=default, GameplayUnityAnimationController tintTarget=null)
        {
            var cue=new CueLease(this,grant,duration,definition.RecycleWhenParticlesFinish);
            try
            {
                if(definition.Kind==GameplayPresentationCueAsset.CueKind.Vfx)
                {
                    if(definition.Prefab==null)throw new InvalidOperationException("VFX prefab is missing.");
                    var pool=CuePool??(_ownedPool??(_ownedPool=new GameObjectPoolModule()));
                    var key=new ResourceKey("Gameplay.DirectPrefab",definition.Prefab.GetInstanceID().ToString(CultureInfo.InvariantCulture));
                    var view=pool.GetOrCreate(key,definition.Prefab.name,definition.Prefab);
                    cue.View=view;cue.Pool=pool;cue.Key=key;cue.Location=definition.Prefab.name;
                    ApplyViewRenderLayer(view);
                    var pose = ResolveCueGeometry(point, end, definition.Offset, definition.Scale, mirror, intensity);
                    view.transform.SetParent(null, false);
                    view.transform.SetPositionAndRotation(pose.Position, pose.Rotation);
                    view.transform.localScale = pose.Scale;
                    if (definition.Follow && parent) view.transform.SetParent(parent, true);
                    cue.Particles=view.GetComponentsInChildren<ParticleSystem>();
                    foreach(var particles in cue.Particles){var main=particles.main;main.stopAction=ParticleSystemStopAction.None;particles.Stop(false,ParticleSystemStopBehavior.StopEmittingAndClear);particles.Play(false);particles.Pause(false);}
                }
                else if(definition.Kind==GameplayPresentationCueAsset.CueKind.Audio)
                {
                    if(definition.Clip==null)throw new InvalidOperationException("Audio clip is missing.");
                    WarmPresentationAudio();
                    var audio=CueAudio??_ownedAudio;
                    cue.Audio=audio.Play(definition.Clip,new AudioPlayOptions{Loop=definition.AudioLoop,Volume=Mathf.Clamp01(definition.Volume*intensity),Pitch=definition.Pitch,Position=point+definition.Offset,FollowTarget=definition.Follow?parent:null});
                    if(!cue.Audio.IsValid){cue.Dispose();return false;}
                }
                else if(definition.Kind==GameplayPresentationCueAsset.CueKind.Tint)
                {
                    if (tintTarget == null || tintTarget._disposed || !tintTarget.Actor.IsTargetable || !parent) return false;
                    float fadeIn = definition.TintFadeIn, fadeOut = definition.TintFadeOut;
                    var color = definition.TintColor;
                    if (!(fadeIn >= 0 && fadeOut >= 0 && fadeIn + fadeOut <= duration + .000001f) ||
                        !float.IsFinite(color.r) || !float.IsFinite(color.g) || !float.IsFinite(color.b) || !float.IsFinite(color.a))
                        throw new ArithmeticException("Tint color must be finite and its fades must fit the Cue duration.");
                    tintTarget._activeTint?.Dispose();
                    var paint = CaptureTint(parent, color);
                    if (paint == null) return false;
                    cue.TintTarget = tintTarget;
                    cue.PaintTint = time => paint(TintWeight(time, duration, fadeIn, fadeOut) * intensity);
                    tintTarget._activeTint = cue;
                    cue.PaintTint(0);
                }
                else return false;
                _cues.Add(cue);
                if(grant.IsValid&&definition.OwnedByAbility&&!Actor.Abilities.TryOwnLifetime(grant,cue)){cue.Dispose();return false;}
                return true;
            }
            catch{cue.Dispose();throw;}
        }

        /// <summary>World placement shared by the runtime player and the editor's simulated anchors.
        /// A segment uses distance for X; intensity affects its transverse scale only.</summary>
        public static (Vector3 Position, Quaternion Rotation, Vector3 Scale) ResolveCueGeometry(
            Vector3 origin, Vector3? end, Vector3 offset, Vector3 scale, bool mirror, float intensity)
        {
            var scaled = scale * intensity;
            if (end.HasValue)
            {
                var direction = end.Value - origin;
                scaled.x = scale.x * direction.magnitude;
                return (origin + direction * .5f + offset, Quaternion.FromToRotation(Vector3.right, direction), scaled);
            }
            if (mirror) { offset.x = -offset.x; scaled.x = -scaled.x; }
            return (origin + offset, Quaternion.identity, scaled);
        }
        private sealed class CueLease:IDisposable
        {
            private readonly GameplayUnityAnimationController _owner;
            private readonly GameplayAbilityHandle _grant;
            private readonly float _duration;
            private readonly bool _recycleWhenParticlesFinish;
            private double _elapsed;
            private bool _disposed;
            internal GameObject View;
            internal ParticleSystem[] Particles;
            internal GameObjectPoolModule Pool;
            internal ResourceKey Key;
            internal string Location;
            internal AudioHandle Audio;
            internal GameplayUnityAnimationController TintTarget;
            internal Action<float> PaintTint;
            internal CueLease(GameplayUnityAnimationController owner,GameplayAbilityHandle grant,float duration,bool recycleWhenParticlesFinish)
            {_owner=owner;_grant=grant;_duration=duration;_recycleWhenParticlesFinish=recycleWhenParticlesFinish;}
            internal void Advance(float delta)
            {
                if(_disposed)return;
                if (TintTarget != null && !TintTarget.Actor.IsTargetable) { Dispose(); return; }
                bool finished=true;
                if(View!=null&&Particles!=null)foreach(var particles in Particles){
                    if(particles==null)continue;
                    particles.Simulate(delta,false,false,false);
                    // IsAlive stays true on the paused systems driven by Simulate. Unity keeps
                    // trail-only particles in particleCount until their points have expired.
                    if(_recycleWhenParticlesFinish&&(particles.time<particles.main.duration||particles.particleCount!=0))
                        finished=false;
                }
                if(_recycleWhenParticlesFinish){
                    if(finished)Dispose();
                    return;
                }
                _elapsed+=delta;if(_elapsed>=_duration)Dispose();else PaintTint?.Invoke((float)_elapsed);
            }
            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                _owner._cues.Remove(this);
                if (_grant.IsValid) _owner.Actor.Abilities.ReleaseOwnedLifetime(_grant, this);
                Action<float> restoreTint = null;
                if (TintTarget != null && ReferenceEquals(TintTarget._activeTint, this))
                {
                    TintTarget._activeTint = null;
                    restoreTint = PaintTint;
                }
                TintTarget = null;
                PaintTint = null;
                var view = View;
                View = null;
                try
                {
                    try { Audio.Stop(); }
                    finally { restoreTint?.Invoke(_duration); }
                }
                finally
                {
                    if (view)
                    {
                        try
                        {
                            foreach (var particles in Particles ?? Array.Empty<ParticleSystem>())
                                if (particles) particles.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                        }
                        finally { ReleasePresentationView(Pool, Key, Location, view); }
                    }
                }
            }
        }
    }
}
