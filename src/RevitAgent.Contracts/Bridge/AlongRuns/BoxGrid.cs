namespace RevitAgent.Contracts.Bridge.AlongRuns
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>Boxes sorted into squares of the plan, so that looking around one place does not go through the whole model. Feet.</summary>
    public sealed class BoxGrid
    {
        private const double Side = 2 / 0.3048;
        private const long MostSquares = 1024; // a box over more than this many squares is looked at every time

        private readonly List<Box> _boxes = new List<Box>();
        private readonly List<int> _large = new List<int>();
        private readonly Dictionary<(int X, int Y), List<int>> _squares = new Dictionary<(int X, int Y), List<int>>();

        public BoxGrid(IEnumerable<Box>? boxes = null)
        {
            foreach (var box in boxes ?? Enumerable.Empty<Box>())
            {
                Add(box);
            }
        }

        /// <summary>The boxes are numbered in the order in which they come.</summary>
        public void Add(Box box)
        {
            var number = _boxes.Count;
            _boxes.Add(box);
            if (Squares(box) is not { } squares)
            {
                _large.Add(number);
                return;
            }

            foreach (var square in squares)
            {
                if (!_squares.TryGetValue(square, out var list))
                {
                    _squares[square] = list = new List<int>();
                }

                list.Add(number);
            }
        }

        /// <summary>The numbers of the boxes that share space with this one, ascending.</summary>
        public List<int> Near(Box box)
        {
            var found = Squares(box) is { } squares ? squares.SelectMany(s => _squares.TryGetValue(s, out var list) ? list : new List<int>()).Concat(_large).Distinct() : Enumerable.Range(0, _boxes.Count);
            return found.Where(i => _boxes[i].Overlaps(box)).OrderBy(i => i).ToList();
        }

        private static IEnumerable<(int X, int Y)>? Squares(Box box)
        {
            var (x0, x1, y0, y1) = (Math.Floor(box.Min.X / Side), Math.Floor(box.Max.X / Side), Math.Floor(box.Min.Y / Side), Math.Floor(box.Max.Y / Side));
            return (x1 - x0 + 1) * (y1 - y0 + 1) > MostSquares ? null
                : Enumerable.Range((int)x0, (int)(x1 - x0) + 1).SelectMany(x => Enumerable.Range((int)y0, (int)(y1 - y0) + 1).Select(y => (x, y)));
        }
    }
}
