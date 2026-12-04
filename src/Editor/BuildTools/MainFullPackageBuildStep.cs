#if UNITY_EDITOR
namespace FRFrame.Editor
{
    public sealed class MainFullPackageBuildStep : IFRFrameBuildStep
    {
        private readonly bool _prepared;

        public string Name => "Build Main Full Package";
        public bool Enabled { get; }

        public MainFullPackageBuildStep(bool enabled = true, bool prepared = false)
        {
            Enabled = enabled;
            _prepared = prepared;
        }

        public FRFrameBuildStepResult Execute(FRFrameBuildContext context)
        {
            if (_prepared)
                MainPackageBuildUtility.BuildPreparedFullPackage(context);
            else
                MainPackageBuildUtility.BuildFullPackage(context);
            return FRFrameBuildStepResult.Passed();
        }
    }
}
#endif
