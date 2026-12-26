namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.ExtensibleStorage;
    using RevitAgent.Contracts.Bridge;

    /// <summary>
    /// Keeps on an element where its sizes come from (<see cref="ElementSource"/>), invisible in Revit. Everybody can read it, only this
    /// add-in (vendor <see cref="BridgeWire.VendorId"/>) can write it.
    /// </summary>
    internal static class SourceStore
    {
        /// <summary>The source the caller gave, checked; null when none.</summary>
        public static string? Asked(object? value)
        {
            if (value == null)
            {
                return null;
            }

            var text = value as string;
            return ElementSource.Problem(text) is { } problem ? throw ToolArgs.Invalid(problem + ".") : text!.Trim();
        }

        public static void Write(IEnumerable<Element> elements, string? source)
        {
            if (source == null)
            {
                return;
            }

            var schema = Schema.Lookup(ElementSource.SchemaId) ?? NewSchema();
            foreach (var e in elements)
            {
                var entity = new Entity(schema);
                entity.Set(ElementSource.Field, source);
                e.SetEntity(entity);
            }
        }

        /// <summary>The source of the element, or null.</summary>
        public static string? Read(Element e)
        {
            if (!(Schema.Lookup(ElementSource.SchemaId) is { } schema))
            {
                return null; // Revit knows the schema as soon as one open model has it
            }

            var entity = e.GetEntity(schema);
            return entity != null && entity.IsValid() ? entity.Get<string>(ElementSource.Field) : null;
        }

        /// <summary>
        /// True for something that stands in the building and so has sizes: with phases, of a model category, not drawn in one view. Without it
        /// the question which elements have no source would find views, lines of centres and settings.
        /// </summary>
        public static bool NeedsOne(Element e) =>
            !e.ViewSpecific && e.Category is { CategoryType: CategoryType.Model, Parent: null } && e.HasPhases()
            && !(e is Panel || e is Mullion || e is FamilyInstance { SuperComponent: { } }); // parts of an element that has one

        private static Schema NewSchema()
        {
            var builder = new SchemaBuilder(ElementSource.SchemaId);
            builder.SetSchemaName(ElementSource.Schema);
            builder.SetVendorId(BridgeWire.VendorId);
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Vendor);
            builder.SetDocumentation("Where the sizes of an element come from, as the AI agent that made or changed it was told: a schedule, a drawing, a person and a date.");
            builder.AddSimpleField(ElementSource.Field, typeof(string)).SetDocumentation("The source as text.");
            return builder.Finish();
        }
    }
}
