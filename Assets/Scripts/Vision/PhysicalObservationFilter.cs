using System;
using Brick2Life.Core;

namespace Brick2Life.Vision
{
    /// <summary>
    /// Stabilizes per-cell physical camera observations with asymmetric hysteresis so transient
    /// projection glare, USB noise, and hand shadows do not cause spurious projection resets.
    /// </summary>
    public sealed class PhysicalObservationFilter
    {
        private readonly int stableFlipFrames;
        private readonly int brickRemovalFlipFrames;
        private readonly int baselineFlipFrames;
        private readonly int maxLocalUnknownHoldCells;
        private readonly int maxUnknownHoldFrames;

        private BoardDefinition definition;
        private BoardCell[] committed;
        private double[] committedConfidence;
        private BoardCell[] candidateState;
        private int[] candidateStreak;
        private int[] unknownHold;
        private int[] framesSinceCommit;
        private BoardCell[] lastRemovedBrick;
        private int[] framesSinceRemoval;
        private bool[] oscillationGuarded;

        public bool HasPendingChanges { get; private set; }

        public PhysicalObservationFilter(
            int stableFlipFrames = 4,
            int baselineFlipFrames = 2,
            int maxLocalUnknownHoldCells = 6,
            int maxUnknownHoldFrames = 6,
            int brickRemovalFlipFrames = 6)
        {
            if (stableFlipFrames < 1) throw new ArgumentOutOfRangeException(nameof(stableFlipFrames));
            if (brickRemovalFlipFrames < 1) throw new ArgumentOutOfRangeException(nameof(brickRemovalFlipFrames));
            if (baselineFlipFrames < 1) throw new ArgumentOutOfRangeException(nameof(baselineFlipFrames));
            if (maxLocalUnknownHoldCells < 0) throw new ArgumentOutOfRangeException(nameof(maxLocalUnknownHoldCells));
            if (maxUnknownHoldFrames < 0) throw new ArgumentOutOfRangeException(nameof(maxUnknownHoldFrames));
            this.stableFlipFrames = stableFlipFrames;
            this.brickRemovalFlipFrames = brickRemovalFlipFrames;
            this.baselineFlipFrames = baselineFlipFrames;
            this.maxLocalUnknownHoldCells = maxLocalUnknownHoldCells;
            this.maxUnknownHoldFrames = maxUnknownHoldFrames;
        }

        public void Reset()
        {
            definition = null;
            committed = null;
            committedConfidence = null;
            candidateState = null;
            candidateStreak = null;
            unknownHold = null;
            framesSinceCommit = null;
            lastRemovedBrick = null;
            framesSinceRemoval = null;
            oscillationGuarded = null;
            HasPendingChanges = false;
        }

        public FrameObservation Filter(FrameObservation raw)
        {
            if (raw == null) throw new ArgumentNullException(nameof(raw));
            if (!raw.Accepted || raw.Cells.Count != raw.Definition.CellCount)
            {
                ClearCandidates();
                HasPendingChanges = false;
                return raw;
            }

            EnsureInitialized(raw.Definition);
            int count = raw.Cells.Count;
            int unknownCount = 0;
            for (int i = 0; i < count; i++)
                if (!raw.Cells[i].State.IsKnown) unknownCount++;

            bool boardOccluded = unknownCount > maxLocalUnknownHoldCells;
            var filtered = new ObservedCell[count];
            bool pending = boardOccluded;

            for (int i = 0; i < count; i++)
            {
                if (framesSinceCommit[i] < 10000) framesSinceCommit[i]++;
                if (framesSinceRemoval[i] < 10000) framesSinceRemoval[i]++;
                ObservedCell rawCell = raw.Cells[i];
                BoardCell rawState = rawCell.State;
                BoardCell current = committed[i];

                if (rawState.SameContent(current))
                {
                    candidateState[i] = null;
                    candidateStreak[i] = 0;
                    unknownHold[i] = 0;
                    if (rawState.IsKnown && rawCell.Confidence.HasValue)
                        committedConfidence[i] = rawCell.Confidence.Value;
                    filtered[i] = rawCell;
                    continue;
                }

                if (!rawState.IsKnown)
                {
                    candidateState[i] = null;
                    candidateStreak[i] = 0;
                    if (current.IsKnown && !boardOccluded && unknownHold[i] < maxUnknownHoldFrames)
                    {
                        unknownHold[i]++;
                        pending = true;
                        filtered[i] = new ObservedCell(current, committedConfidence[i]);
                    }
                    else
                    {
                        committed[i] = BoardCell.Unknown;
                        committedConfidence[i] = 0;
                        unknownHold[i] = 0;
                        filtered[i] = rawCell;
                    }
                    continue;
                }

                unknownHold[i] = 0;
                if (boardOccluded)
                {
                    // Do not accumulate transitions while large regions of the board are occluded.
                    candidateState[i] = null;
                    candidateStreak[i] = 0;
                    filtered[i] = current.IsKnown ? new ObservedCell(current, committedConfidence[i]) : rawCell;
                    continue;
                }

                if (candidateState[i] != null && candidateState[i].SameContent(rawState))
                    candidateStreak[i]++;
                else
                {
                    candidateState[i] = rawState;
                    candidateStreak[i] = 1;
                }

                int needed;
                double conf = rawCell.Confidence ?? 1.0;
                if (!current.IsKnown)
                    needed = baselineFlipFrames;
                else if (current.Occupancy == Occupancy.Occupied)
                {
                    if (oscillationGuarded[i])
                        needed = conf >= 0.88 ? Math.Max(brickRemovalFlipFrames + 12, 18) : brickRemovalFlipFrames + 18;
                    else if (framesSinceCommit[i] <= 22 && conf < 0.90)
                        needed = brickRemovalFlipFrames + 8;
                    else if (conf < 0.80)
                        needed = brickRemovalFlipFrames + 5;
                    else
                        needed = brickRemovalFlipFrames;
                }
                else
                    needed = stableFlipFrames;
                if (candidateStreak[i] >= needed)
                {
                    if (current.Occupancy == Occupancy.Occupied && rawState.Occupancy == Occupancy.Empty)
                    {
                        lastRemovedBrick[i] = current;
                        framesSinceRemoval[i] = 0;
                        oscillationGuarded[i] = false;
                    }
                    else if (rawState.Occupancy == Occupancy.Occupied)
                    {
                        if (lastRemovedBrick[i] != null && lastRemovedBrick[i].SameContent(rawState) && framesSinceRemoval[i] <= 80)
                            oscillationGuarded[i] = true;
                        lastRemovedBrick[i] = null;
                    }
                    committed[i] = rawState;
                    committedConfidence[i] = conf;
                    framesSinceCommit[i] = 0;
                    candidateState[i] = null;
                    candidateStreak[i] = 0;
                    filtered[i] = rawCell;
                }
                else
                {
                    pending = true;
                    filtered[i] = current.IsKnown
                        ? new ObservedCell(current, committedConfidence[i])
                        : new ObservedCell(BoardCell.Unknown, rawCell.Confidence, "确认物理布局中。");
                }
            }

            HasPendingChanges = pending;
            return new FrameObservation(
                raw.Definition,
                raw.FrameId,
                raw.SessionId,
                raw.Sequence,
                raw.CapturedAtUtc,
                raw.CalibrationId,
                filtered);
        }

        private void EnsureInitialized(BoardDefinition nextDefinition)
        {
            if (definition != null && definition.IsCompatible(nextDefinition) && committed != null)
                return;
            definition = nextDefinition;
            int n = nextDefinition.CellCount;
            committed = new BoardCell[n];
            committedConfidence = new double[n];
            candidateState = new BoardCell[n];
            candidateStreak = new int[n];
            unknownHold = new int[n];
            framesSinceCommit = new int[n];
            lastRemovedBrick = new BoardCell[n];
            framesSinceRemoval = new int[n];
            oscillationGuarded = new bool[n];
            for (int i = 0; i < n; i++) committed[i] = BoardCell.Unknown;
        }

        private void ClearCandidates()
        {
            if (candidateState == null) return;
            Array.Clear(candidateState, 0, candidateState.Length);
            Array.Clear(candidateStreak, 0, candidateStreak.Length);
            Array.Clear(unknownHold, 0, unknownHold.Length);
        }
    }
}
