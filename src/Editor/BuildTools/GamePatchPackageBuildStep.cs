#if UNITY_EDITOR
namespace FRFrame.Editor
{
    public sealed class GamePatchPackageBuildStep : IFRFrameBuildStep
    {
        private readonly string _oldFileManifestPath;

        private readonly bool _startNewRelease;

        public string Name => "Build Game Patch Package";
        public bool Enabled { get; }

        public GamePatchPackageBuildStep(string oldFileManifestPath, bool enabled = true, bool startNewRelease = true)
        {
            _oldFileManifestPath = oldFileManifestPath;
            Enabled = enabled;
            _startNewRelease = startNewRelease;
        }

        public FRFrameBuildStepResult Execute(FRFrameBuildContext context)
        {
            GamePackageBuildUtility.BuildPatchPackage(context, _oldFileManifestPath, _startNewRelease, preparePlatform: true);
            return FRFrameBuildStepResult.Passed();
        }
    }
}
#endif
