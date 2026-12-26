namespace RevitAgent.Contracts.Bridge.Look
{
    using System;

    /// <summary>
    /// Why an asked element is not in the picture, from what Revit tells about it, with what to do about it. Compiled into the Bridge as
    /// linked source; plain C# for net48 and net8+.
    /// </summary>
    public sealed class WhyHidden
    {
        /// <summary>The view an annotation or a detail line belongs to; null for the others.</summary>
        public string? OwnerView { get; set; }

        /// <summary>It has a shape somewhere in the model.</summary>
        public bool HasBody { get; set; } = true;

        public bool WorksetIsClosed { get; set; }

        /// <summary>The name of a design option that is not the primary one; null for the others.</summary>
        public string? OtherOption { get; set; }

        /// <summary>What Revit calls its state in the phase of the view (ElementOnPhaseStatus); null when it has none.</summary>
        public string? Phase { get; set; }

        /// <summary>The name of its category when that is switched off in the view; null for the others.</summary>
        public string? HiddenCategory { get; set; }

        /// <summary>It is an annotation (a level, a grid, a tag), which a close look leaves out unless asked.</summary>
        public bool IsLeftOutAnnotation { get; set; }

        public string From { get; set; } = LookWords.Plan;

        /// <summary>How far it reaches, measured from where the picture begins in the direction of the look (a plan: from the cut down).</summary>
        public double Near { get; set; }

        public double Far { get; set; }

        /// <summary>How deep the picture goes.</summary>
        public double Depth { get; set; }

        public string Text()
        {
            if (OwnerView != null)
            {
                return "it belongs to the view '" + OwnerView + "': export that view (name)";
            }

            if (WorksetIsClosed)
            {
                return "its workset is closed";
            }

            if (OtherOption != null)
            {
                return "it is in the design option '" + OtherOption + "', which is not the primary one";
            }

            if (!HasBody)
            {
                return "it has no shape in the model";
            }

            if (IsLeftOutAnnotation)
            {
                return "it is an annotation: pass annotations true";
            }

            if (HiddenCategory != null)
            {
                return "the category " + HiddenCategory + " is hidden in new views of this model";
            }

            var state = Phase == "Future" ? "not built yet" : Phase == "Past" || Phase == "Demolished" ? "demolished" : Phase == "Temporary" ? "temporary" : null;
            if (state != null)
            {
                return "it is " + state + " in the phase of the picture";
            }

            if (Far < 0)
            {
                return From == LookWords.Plan ? "it lies above the cut of the plan: use from top, or ask for it alone"
                    : "it lies in front of the cut: put its id first, or look from the other side";
            }

            return Near > Depth ? "it lies behind the depth of the picture: pass a larger margin" : "Revit does not show it in this view: try another from";
        }
    }
}
