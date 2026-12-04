#if UNITY_EDITOR
namespace FRFrame.Editor
{
    public sealed class MainPatchPackageBuildStep : IFRFrameBuildStep
    {
        private readonly string _oldFileManifestPath;

        private readonly bool _startNewRelease;
        private (string Path, string Version, MainPackageFileManifest Files)? _baseline;

        public string Name => "Build Main Patch Package";
        public bool Enabled { get; }

        public MainPatchPackageBuildStep(string oldFileManifestPath, bool enabled = true, bool startNewRelease = true)
        {
            _oldFileManifestPath = oldFileManifestPath;
            Enabled = enabled;
            _startNewRelease = startNewRelease;
        }

        internal void Prepare(FRFrameBuildContext context)
        {
            _baseline = MainPackageBuildUtility.PreparePatchRelease(context, _oldFileManifestPath, _startNewRelease);
        }

        public FRFrameBuildStepResult Execute(FRFrameBuildContext context)
        {
            if (_baseline.HasValue)
                MainPackageBuildUtility.BuildPreparedPatchPackage(context, _baseline.Value);
            else
                MainPackageBuildUtility.BuildPatchPackage(context, _oldFileManifestPath, _startNewRelease);
            return FRFrameBuildStepResult.Passed();
        }
    }
}
#endif
