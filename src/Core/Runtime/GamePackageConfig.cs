using UnityEngine;
using UnityEngine.Video;

namespace FRFrame
{
    [CreateAssetMenu(menuName = "FRFrame/Game/Game Package Config", fileName = "GamePackageConfig")]
    public sealed class GamePackageConfig : ScriptableObject
    {
        public string gameId;
        public string displayName;
        public string entryScene;
        public UIConfigGroup uiConfigGroup;
        public Sprite icon;
        public VideoClip backgroundVideo;
        public StartupAnimation spine = new StartupAnimation();
        public StartupAnimation live2D = new StartupAnimation();

        /// <summary>启动动画由预制体自身播放，背景图按屏幕比例居中裁切。</summary>
        [System.Serializable]
        public sealed class StartupAnimation
        {
            [Tooltip("自带循环动画的 SkeletonAnimation、SkeletonGraphic 或 Live2D 预制体")]
            public GameObject prefab;
            public Sprite background;
            [Tooltip("相对屏幕中心的偏移，屏幕高度为 1080 单位")]
            public Vector2 position;
            [Tooltip("相对预制体原始大小的缩放，世界空间相机可见高度为 10")]
            [Min(0.01f)] public float scale = 1f;
        }
    }
}
