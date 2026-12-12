using Brick2Life.Core;
using Brick2Life.Vision;

namespace Brick2Life.Simulation
{
    public enum ProjectionSampleStatus { Inactive, Matched, Unavailable }

    public interface IRealProjectorCommandSource
    {
        void TrackCamera(bool enabled);
        int TargetDisplayIndex { get; }
        bool OutputEnabled { get; }
        ProjectionSampleStatus SampleProjectedCommands(
            BoardDefinition definition,
            VisionCalibration floorCalibration,
            VisionCalibration topCalibration,
            double receivedAt, double delay,
            out CellProjection floorProjection,
            out CellProjection topProjection);
    }
}
