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
        private BoardCell[] largeChange;
        private int largeChangeStreak;

        public bool HasPendingChanges { get; private set; }
        public bool OcclusionSuspected { get; private set; }

        // A missing frame breaks consecutive evidence but must not erase the committed board.
        public void Interrupt()
        {
            ClearCandidates();
            largeChange = null;
            largeChangeStreak = 0;
            HasPendingChanges = OcclusionSuspected = false;
        }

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
            Interrupt();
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
                Interrupt();
                return raw;
            }

            EnsureInitialized(raw.Definition);
            int count = raw.Cells.Count;
            int unknownCount = 0, changes = 0;
            for (int i = 0; i < count; i++)
            {
                BoardCell cell = Evidence(raw.Cells[i], committed[i]);
                if (!cell.IsKnown) unknownCount++;
                else if (committed[i].IsKnown && !cell.SameContent(committed[i])) changes++;
            }

            // Freeze the entire board, including confidently misclassified cells beside an occlusion.
            // A genuine bulk edit can still pass once its full layout stops moving.
            bool moving = WaitForLargeChange(raw, unknownCount == 0 && changes > maxLocalUnknownHoldCells);
            OcclusionSuspected = unknownCount > maxLocalUnknownHoldCells || moving;
            if (OcclusionSuspected)
            {
                ClearCandidates();
                HasPendingChanges = true;
                if (unknownCount > 0) return raw;
            }
            var filtered = new ObservedCell[count];
            bool pending = unknownCount > 0 || moving;

            for (int i = 0; i < count; i++)
            {
                if (framesSinceCommit[i] < 10000) framesSinceCommit[i]++;
                if (framesSinceRemoval[i] < 10000) framesSinceRemoval[i]++;
                ObservedCell rawCell = raw.Cells[i];
                BoardCell current = committed[i];
                BoardCell rawState = Evidence(rawCell, current);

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
                    if (current.IsKnown && unknownHold[i] < maxUnknownHoldFrames)
                    {
                        unknownHold[i]++;
                        pending = true;
                        filtered[i] = new ObservedCell(current, committedConfidence[i]);
                    }
                    else
                    {
                        // Expose the unknown after the grace period without weakening removal hysteresis.
                        filtered[i] = rawCell.State.IsKnown
                            ? new ObservedCell(BoardCell.Unknown, 0, "投影高光遮住积木，等待底色。")
                            : rawCell;
                    }
                    continue;
                }

                unknownHold[i] = 0;
                if (unknownCount > 0 || moving)
                {
                    // Even a small unknown region can hide the other end of a move.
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

        // A projected white patch can be compatible with an empty table without showing any
        // table color. Repetition alone can never turn zero evidence into a confirmed removal.
        private static BoardCell Evidence(ObservedCell sample, BoardCell previous) =>
            previous.Occupancy == Occupancy.Occupied && sample.State.Occupancy == Occupancy.Empty &&
            sample.Confidence == 0 ? BoardCell.Unknown : sample.State;

        private bool WaitForLargeChange(FrameObservation raw, bool large)
        {
            if (!large)
            {
                largeChange = null;
                largeChangeStreak = 0;
                return false;
            }
            if (largeChange == null) largeChange = new BoardCell[raw.Cells.Count];
            for (int i = 0; i < largeChange.Length; ++i)
            {
                BoardCell cell = raw.Cells[i].State;
                if (largeChange[i] == null || !cell.SameContent(largeChange[i])) largeChangeStreak = 0;
                largeChange[i] = cell;
            }
            return ++largeChangeStreak < stableFlipFrames;
        }

        private void EnsureInitialized(BoardDefinition nextDefinition)
        {
            if (definition != null && definition.IsCompatible(nextDefinition) && committed != null)
                return;
            Interrupt();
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
