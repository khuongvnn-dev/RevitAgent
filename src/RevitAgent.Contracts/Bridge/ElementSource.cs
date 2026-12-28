namespace RevitAgent.Contracts.Bridge
{
    using System;

    /// <summary>
    /// Where the sizes of an element come from ("door schedule row 4"): a text the caller gives, kept invisibly on the element in Revit's
    /// Extensible Storage. These constants must never change: models keep the schema. Shared (linked source) by the gateway and the Bridge.
    /// </summary>
    public static class ElementSource
    {
        /// <summary>The name of the text among the filters, fields and groups of model_query_elements: no parameter, and no member path either.</summary>
        public const string Key = "@source";

        public const string Schema = "RevitAgentSource";
        public const string Field = "Source";
        public const int MaxLength = 300;

        /// <summary>The id of the schema, version 1 of the text "Source".</summary>
        public static readonly Guid SchemaId = new Guid("22a98f09-6bcc-45c0-90f1-9059bcfd6da4");

        /// <summary>What is wrong with a source the caller gave, or null.</summary>
        public static string? Problem(string? text) => string.IsNullOrWhiteSpace(text)
            ? "source must be a text that says where the sizes come from, for example \"door schedule row 4\""
            : text!.Trim().Length > MaxLength ? "source is longer than " + MaxLength + " characters" : null;
    }
}
