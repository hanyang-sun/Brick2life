using Brick2Life.Core;
using Brick2Life.Vision;

namespace Brick2Life.Simulation
{
    public interface IRealProjectorCommandSource
    {
        bool TrySampleProjectedCommands(
            BoardDefinition definition,
            VisionCalibration floorCalibration,
            VisionCalibration topCalibration,
            out CellProjection floorProjection,
            out CellProjection topProjection);
    }
}
