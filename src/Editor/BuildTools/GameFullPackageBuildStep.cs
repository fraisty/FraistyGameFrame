#if UNITY_EDITOR
namespace FRFrame.Editor
{
    public sealed class GameFullPackageBuildStep : IFRFrameBuildStep
    {
        private readonly bool _startNewRelease;

        public string Name => "Build Game Full Package";
        public bool Enabled { get; }

        public GameFullPackageBuildStep(bool enabled = true, bool startNewRelease = true)
        {
            Enabled = enabled;
            _startNewRelease = startNewRelease;
        }

        public FRFrameBuildStepResult Execute(FRFrameBuildContext context)
        {
            GamePackageBuildUtility.BuildFullPackage(context, _startNewRelease, preparePlatform: true);
            return FRFrameBuildStepResult.Passed();
        }
    }
}
#endif
