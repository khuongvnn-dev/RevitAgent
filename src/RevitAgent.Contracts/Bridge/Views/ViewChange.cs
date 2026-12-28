namespace RevitAgent.Contracts.Bridge.Views
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    internal enum BoxMode
    {
        Off,
        On,
        Box,
        Fit,
    }

    /// <summary>What a caller wants of the crop or the section box of a view: on, off, a box, or one that fits elements.</summary>
    internal sealed class BoxRequest
    {
        private const string Forms = "on, off, fit, {min, max} or {fit: [ids or categories], margin}";

        private static readonly string[] Keys = { "min", "max", "fit", "margin" };

        private BoxRequest(BoxMode mode) => Mode = mode;

        public BoxMode Mode { get; }

        /// <summary>Two or three numbers in feet.</summary>
        public double[] Min { get; private set; } = new double[0];

        public double[] Max { get; private set; } = new double[0];

        /// <summary>Element ids (long) and categories (string) to fit; empty for the whole building.</summary>
        public List<object> Fit { get; private set; } = new List<object>();

        /// <summary>Feet.</summary>
        public double Margin { get; private set; }

        /// <param name="lengths">Gets true when the request has a length, so the call needs units.</param>
        public static BoxRequest? Read(object? value, double feet, string what, List<string> problems, ref bool lengths)
        {
            BoxRequest? Wrong(string problem)
            {
                problems.Add(what + " " + problem);
                return null;
            }

            if (!(value is WireObject o))
            {
                return WireValues.AsString(value)?.Trim().ToLowerInvariant() switch
                {
                    "on" or "true" => new BoxRequest(BoxMode.On),
                    "off" or "false" or "none" => new BoxRequest(BoxMode.Off),
                    "fit" => new BoxRequest(BoxMode.Fit),
                    _ => Wrong("must be " + Forms),
                };
            }

            var unknown = o.Keys.Where(k => !Keys.Contains(k)).ToList();
            if (unknown.Count > 0)
            {
                return Wrong("has unknown " + string.Join(", ", unknown) + "; it is " + Forms);
            }

            double margin;
            try
            {
                margin = (WireValues.AsDouble(o["margin"]) ?? 0) * feet;
            }
            catch (FormatException)
            {
                return Wrong("has a margin that is no number");
            }

            lengths |= o["margin"] != null || o["min"] != null;
            if (o["fit"] is { } fit)
            {
                if ((o["min"] ?? o["max"]) != null)
                {
                    return Wrong("takes min and max, or fit, not both");
                }

                var things = Things(fit);
                return things == null
                    ? Wrong("needs in fit a list of element ids and categories (OST_Walls), or all")
                    : new BoxRequest(BoxMode.Fit) { Margin = margin, Fit = things };
            }

            var (min, max) = (Numbers(o["min"], feet), Numbers(o["max"], feet));
            return min == null || max == null || min.Length != max.Length
                ? Wrong("needs min and max, both [x, y] or both [x, y, z] (in a section [along, z]), or fit")
                : new BoxRequest(BoxMode.Box) { Min = min.Select((v, i) => Math.Min(v, max[i]) - margin).ToArray(), Max = max.Select((v, i) => Math.Max(v, min[i]) + margin).ToArray() };
        }

        internal static double[]? Numbers(object? value, double feet)
        {
            try
            {
                return value is List<object?> list && list.Count is 2 or 3 && list.All(n => n != null && !(n is bool)) ? list.Select(n => WireValues.AsDouble(n)!.Value * feet).ToArray() : null;
            }
            catch (FormatException)
            {
                return null;
            }
        }

        private static List<object>? Things(object fit)
        {
            if (fit is bool all)
            {
                return all ? new List<object>() : null;
            }

            var list = ViewChange.ListOf(fit);
            return list?.Count == 1 && string.Equals(list[0] as string, "all", StringComparison.OrdinalIgnoreCase) ? new List<object>() : list;
        }
    }

    /// <summary>Where a view stands on its sheet, and its title there; feet in the coordinates of the sheet.</summary>
    internal sealed class SheetPlace
    {
        private static readonly string[] Keys = { "at", "title", "title_at", "title_length" };

        public double[]? At { get; private set; }

        /// <summary>on, off or the name of a viewport type.</summary>
        public string? Title { get; private set; }

        public double[]? TitleAt { get; private set; }

        public double? TitleLength { get; private set; }

        public static SheetPlace? Read(object? value, double feet, string what, List<string> problems, ref bool lengths)
        {
            if (!(value is WireObject o) || o.Count == 0 || o.Keys.Any(k => !Keys.Contains(k)))
            {
                problems.Add(what + " must be an object with " + string.Join(", ", Keys));
                return null;
            }

            var place = new SheetPlace();
            foreach (var key in new[] { "at", "title_at" })
            {
                if (o[key] is { } point)
                {
                    lengths = true;
                    var numbers = BoxRequest.Numbers(point, feet);
                    if (numbers == null)
                    {
                        problems.Add(what + "." + key + " must be [x, y] on the sheet (at: the middle of a view, the top left corner of a schedule)");
                    }
                    else if (key == "at")
                    {
                        place.At = numbers;
                    }
                    else
                    {
                        place.TitleAt = numbers;
                    }
                }
            }

            if (o["title"] is { } title)
            {
                place.Title = title is bool shown ? (shown ? "on" : "off") : WireValues.AsString(title)?.Trim();
            }

            if (o["title_length"] is { } length)
            {
                lengths = true;
                try
                {
                    place.TitleLength = WireValues.AsDouble(length) * feet;
                }
                catch (FormatException)
                {
                    problems.Add(what + ".title_length must be a number");
                }
            }

            return place;
        }
    }

    /// <summary>
    /// One entry of <c>changes</c> in view_change. The gateway checks with it before anything goes to Revit, the Bridge works from it. Compiled
    /// into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    internal sealed class ViewChange
    {
        public static readonly string[] Keys = { "views", "set", "crop", "annotation_crop", "section_box", "hide", "show", "datums", "place" };

        /// <summary>Names, sheet numbers or ids, as the caller wrote them.</summary>
        public List<object> Views { get; private set; } = new List<object>();

        public WireObject Set { get; private set; } = new WireObject();

        public BoxRequest? Crop { get; private set; }

        public BoxRequest? SectionBox { get; private set; }

        public bool? AnnotationCrop { get; private set; }

        /// <summary>How far the annotation crop lies outside the crop, in feet on paper.</summary>
        public double? AnnotationOffset { get; private set; }

        /// <summary>Ids (long), and categories or classes of them (string).</summary>
        public List<object> Hide { get; private set; } = new List<object>();

        public List<object> Show { get; private set; } = new List<object>();

        /// <summary>How far the lines of grids and levels reach beyond the crop, in feet; null to leave them.</summary>
        public double? Datums { get; private set; }

        public SheetPlace? Place { get; private set; }

        /// <summary>The change, or what could be read of it: with a problem in <paramref name="problems"/> it must not be used.</summary>
        public static ViewChange Read(object? raw, string what, double feet, List<string> problems, ref bool lengths)
        {
            var change = new ViewChange();
            if (!(raw is WireObject o))
            {
                problems.Add(what + " must be an object");
                return change;
            }

            var unknown = o.Keys.Where(k => !Keys.Contains(k)).ToList();
            if (unknown.Count > 0)
            {
                problems.Add(what + " has unknown " + string.Join(", ", unknown) + "; allowed: " + string.Join(", ", Keys) + " (scale, template, name and other settings go into set)");
            }

            change.Views = ListOf(o["views"], textIsId: false) ?? new List<object>();
            if (change.Views.Count == 0)
            {
                problems.Add(what + ".views must list names, sheet numbers or ids of views or view templates");
            }

            if (Keys.Skip(1).All(k => o[k] == null))
            {
                problems.Add(what + " changes nothing: pass one of " + string.Join(", ", Keys.Skip(1)));
            }

            if (o["set"] is WireObject set)
            {
                change.Set = set;
            }
            else if (o["set"] != null)
            {
                problems.Add(what + ".set must be an object {setting: value}: scale, detail_level, visual_style, template, apply_template, underlay, scope_box, crop_visible, far_clip, name or a parameter of the view; the value none takes off a template, an underlay or a scope box");
            }

            if (o["crop"] is { } crop)
            {
                change.Crop = BoxRequest.Read(crop, feet, what + ".crop", problems, ref lengths);
            }

            if (o["section_box"] is { } box)
            {
                change.SectionBox = BoxRequest.Read(box, feet, what + ".section_box", problems, ref lengths);
                if (change.SectionBox is { Mode: BoxMode.Box } solid && solid.Min.Length != 3)
                {
                    problems.Add(what + ".section_box needs min and max as [x, y, z]");
                }
            }

            foreach (var list in new[] { "hide", "show" })
            {
                if (o[list] is { } given)
                {
                    var things = ListOf(given);
                    if (things == null || things.Count == 0)
                    {
                        problems.Add(what + "." + list + " must list categories (OST_Grids or the name in Revit), element ids, or " + string.Join(", ", ViewWords.Classes));
                    }
                    else if (list == "hide")
                    {
                        change.Hide = things;
                    }
                    else
                    {
                        change.Show = things;
                    }
                }
            }

            var both = change.Hide.Select(Word).Intersect(change.Show.Select(Word), StringComparer.OrdinalIgnoreCase).ToList();
            if (both.Count > 0)
            {
                problems.Add(what + " hides and shows " + string.Join(", ", both));
            }

            if (o["annotation_crop"] is { } annotation && SwitchOrLength(annotation, feet, what + ".annotation_crop", "how far it lies outside the crop on paper", problems) is { } margin)
            {
                (change.AnnotationCrop, change.AnnotationOffset) = margin;
                lengths |= margin.Length != null;
                if (margin.Length < 0)
                {
                    problems.Add(what + ".annotation_crop cannot be negative");
                }
            }

            if (o["datums"] is { } datums && SwitchOrLength(datums, feet, what + ".datums", "how far the lines reach beyond the crop", problems) is { } reach)
            {
                change.Datums = reach.On ? reach.Length ?? 0 : (double?)null;
                lengths |= reach.Length != null;
            }

            if (o["place"] is { } place)
            {
                change.Place = SheetPlace.Read(place, feet, what + ".place", problems, ref lengths);
            }

            return change;
        }

        /// <summary>Ids (long) and texts from a list or from one of them alone; null when there is something else in it.</summary>
        /// <param name="textIsId">"123" is an id; not so for views, because sheets have such numbers.</param>
        internal static List<object>? ListOf(object? value, bool textIsId = true)
        {
            var given = value as List<object?> ?? (value == null ? new List<object?>() : new List<object?> { value });
            var things = new List<object>();
            foreach (var thing in given)
            {
                if (thing == null || thing is bool || thing is WireObject || thing is List<object?> || !(WireValues.AsString(thing)?.Trim() is { Length: > 0 } text))
                {
                    return null;
                }

                things.Add(long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var id) && (textIsId || !(thing is string)) ? id : (object)text);
            }

            return things;
        }

        private static string Word(object thing) => Convert.ToString(thing, CultureInfo.InvariantCulture)!;

        private static (bool On, double? Length)? SwitchOrLength(object value, double feet, string what, string length, List<string> problems)
        {
            switch (WireValues.AsString(value)?.Trim().ToLowerInvariant())
            {
                case "true":
                case "on":
                    return (true, null);
                case "false":
                case "off":
                    return (false, null);
            }

            try
            {
                if (WireValues.AsDouble(value) is { } number)
                {
                    return (true, number * feet);
                }
            }
            catch (FormatException)
            {
                // told below
            }

            problems.Add(what + " must be true, false or a number: " + length);
            return null;
        }
    }
}
