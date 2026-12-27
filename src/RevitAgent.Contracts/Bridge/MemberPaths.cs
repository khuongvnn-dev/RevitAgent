namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Reflection;
    using System.Text.RegularExpressions;
    using RevitAgent.Contracts.Bridge.Wire;

    // Read-only member paths for model_query_elements ("@GetBoxCenter", "@ViewId.Scale", "@*"): the path parser, the
    // allowlist policy and the reflection walker. Pure BCL (netstandard2.0, net48, net8): compiled into Contracts for the
    // tests and linked as source into the Bridge, where RevitMemberHost adds the Revit converters and descriptors.
    // Design and rationale: docs/architecture/decisions/adr-008-read-only-member-paths.md.

    /// <summary>Per-field error codes of a member path. A field error never fails the whole call.</summary>
    public static class MemberPathErrors
    {
        public const string InvalidPath = "invalid_path";
        public const string NotFound = "not_found";
        public const string NotAllowed = "member_not_allowed";
        public const string Threw = "threw";
        public const string Null = "null";
        public const string BudgetExceeded = "budget_exceeded";

        /// <summary>Revit may be calculating the value just now, and asking for it could hang Revit.</summary>
        public const string Calculating = "calculating";
    }

    /// <summary>One member of a path: a name and, only for the BoundingBox descriptor, an argument (owner / active).</summary>
    public sealed class MemberSegment
    {
        public MemberSegment(string name, string? argument)
        {
            Name = name;
            Argument = argument;
        }

        public string Name { get; }

        /// <summary>Lower-case argument of a descriptor such as <c>BoundingBox(owner)</c>; null when none.</summary>
        public string? Argument { get; }

        public override string ToString() => Argument == null ? Name : Name + "(" + Argument + ")";
    }

    /// <summary>
    /// A parsed member path: <c>@*</c> (list the element's members), <c>@A.B.C</c> (read), <c>@A.B.*</c> (list a nested
    /// object's members). Names are identifiers; only <c>BoundingBox</c> takes an argument (<c>owner</c> or <c>active</c>).
    /// </summary>
    public sealed class MemberPath
    {
        /// <summary>Most member segments a path may have (a trailing <c>*</c> is not counted).</summary>
        public const int MaxSegments = 6;

        /// <summary>The one member that takes an argument (a hand-written descriptor in the Bridge).</summary>
        public const string BoundingBoxDescriptor = "BoundingBox";

        private const int MaxLength = 256;
        private static readonly string[] BoundingBoxArguments = { "owner", "active" };
        private static readonly Regex SegmentPattern = new Regex(@"^([A-Za-z_][A-Za-z0-9_]*)\s*(?:\(\s*([A-Za-z]*)\s*\))?$", RegexOptions.CultureInvariant);

        private MemberPath(string text, IReadOnlyList<MemberSegment> segments, bool listMembers)
        {
            Text = text;
            Segments = segments;
            ListMembers = listMembers;
        }

        /// <summary>The field text as the agent passed it (the key of the field in the result).</summary>
        public string Text { get; }

        public IReadOnlyList<MemberSegment> Segments { get; }

        /// <summary>True for a trailing <c>*</c>: list the members of the value the segments lead to.</summary>
        public bool ListMembers { get; }

        /// <summary>A <c>fields</c> entry is a member path when it starts with '@'; everything else is a parameter name.</summary>
        public static bool IsMemberPath(string? field) => field != null && field.TrimStart().StartsWith("@", StringComparison.Ordinal) && field.Trim() != ElementSource.Key;

        /// <summary>Parses a field such as <c>@ViewId.CropBox</c>; null with an actionable <paramref name="error"/> when malformed.</summary>
        public static MemberPath? TryParse(string text, out string? error)
        {
            error = null;
            var trimmed = (text ?? string.Empty).Trim();
            if (!trimmed.StartsWith("@", StringComparison.Ordinal))
            {
                error = "A member path starts with '@', e.g. @GetBoxCenter.";
                return null;
            }

            if (trimmed.Length > MaxLength)
            {
                error = "Member path is longer than " + MaxLength + " characters.";
                return null;
            }

            var body = trimmed.Substring(1).Trim();
            if (body.Length == 0)
            {
                error = "'@' needs a member path, e.g. @GetBoxCenter, @ViewId.Scale, or @* to list the readable members.";
                return null;
            }

            var parts = body.Split('.');
            var segments = new List<MemberSegment>();
            var listMembers = false;
            for (var i = 0; i < parts.Length; i++)
            {
                var part = parts[i].Trim();
                if (part == "*")
                {
                    if (i != parts.Length - 1)
                    {
                        error = "'*' (list members) may only end a path, e.g. @ViewId.*.";
                        return null;
                    }

                    listMembers = true;
                    continue;
                }

                var m = SegmentPattern.Match(part);
                if (!m.Success)
                {
                    error = "'" + part + "' is not a member name. Use names separated by '.', e.g. @ViewId.CropBox; only BoundingBox takes an argument: @BoundingBox(owner).";
                    return null;
                }

                var name = m.Groups[1].Value;
                var argument = m.Groups[2].Success && m.Groups[2].Value.Length > 0 ? m.Groups[2].Value.ToLowerInvariant() : null;
                var isBoundingBox = string.Equals(name, BoundingBoxDescriptor, StringComparison.OrdinalIgnoreCase);
                if (m.Groups[2].Success && !isBoundingBox)
                {
                    error = "'" + name + "' cannot take arguments: only BoundingBox does (@BoundingBox, @BoundingBox(owner), @BoundingBox(active)).";
                    return null;
                }

                if (argument != null && Array.IndexOf(BoundingBoxArguments, argument) < 0)
                {
                    error = "BoundingBox takes 'owner' (the element's owner view, e.g. its sheet) or 'active' (the active view), or nothing (model extents).";
                    return null;
                }

                segments.Add(new MemberSegment(isBoundingBox ? BoundingBoxDescriptor : name, argument));
            }

            if (segments.Count > MaxSegments)
            {
                error = "A member path has at most " + MaxSegments + " members (got " + segments.Count + ").";
                return null;
            }

            return new MemberPath(trimmed, segments, listMembers);
        }

        /// <summary>The path up to (excluding) segment <paramref name="count"/>, for messages: <c>@ViewId.</c>.</summary>
        public string Prefix(int count) =>
            "@" + string.Join(".", Segments.Take(count).Select(s => s.ToString())) + (count > 0 ? "." : string.Empty);
    }

    /// <summary>Result of looking a member name up on a type.</summary>
    public sealed class MemberLookup
    {
        public MemberLookup(MemberInfo? member, MemberInfo? refused, string? refusal)
        {
            Member = member;
            Refused = refused;
            Refusal = refusal;
        }

        /// <summary>The allowed member to read; null when none.</summary>
        public MemberInfo? Member { get; }

        /// <summary>A member of that name the policy refused (when no allowed one exists); null when none exists.</summary>
        public MemberInfo? Refused { get; }

        public string? Refusal { get; }

        public bool Found => Member != null;

        public bool Exists => Member != null || Refused != null;
    }

    /// <summary>
    /// The ALLOWLIST that decides which members a path may read (ADR-008). Allowed: public instance members declared on a
    /// type in the API namespace (Autodesk.Revit.DB and its sub-namespaces): properties with a getter and no index
    /// parameters, and methods with zero parameters, a non-void return and a name starting with Get/Is/Has/Can followed by
    /// an upper-case letter (or nothing). Everything else is refused. On top, as defence in depth: a hard deny of names that
    /// start with a verb that changes the model or the session (Close, Save, Delete, Set, ...), of geometry return types
    /// (out of scope), and of [Obsolete] members. The namespace predicate is injectable so tests can use fake types.
    /// </summary>
    public sealed class MemberReadPolicy
    {
        private const BindingFlags InstanceMembers = BindingFlags.Public | BindingFlags.Instance;

        private static readonly string[] QueryPrefixes = { "Get", "Is", "Has", "Can" };

        private static readonly string[] DeniedPrefixes =
        {
            "Close", "Save", "Delete", "Set", "Dispose", "Regenerate", "Reload", "Export", "Print", "Open", "Load", "Unload",
            "Purge", "Synchronize", "Relinquish", "Commit", "Rollback", "Start", "Create", "New", "Add", "Remove",
        };

        /// <summary>Geometry types (simple names in the API namespace); any type deriving from or containing one is refused.</summary>
        private static readonly HashSet<string> GeometryTypeNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "GeometryElement", "GeometryInstance", "Solid", "Mesh", "Face", "Edge", "FaceArray", "EdgeArray", "EdgeArrayArray",
        };

        private readonly Func<string?, bool> _isApiNamespace;
        private readonly ConcurrentDictionary<Type, IReadOnlyList<MemberInfo>> _readable = new ConcurrentDictionary<Type, IReadOnlyList<MemberInfo>>();
        private readonly ConcurrentDictionary<string, MemberLookup> _lookups = new ConcurrentDictionary<string, MemberLookup>(StringComparer.Ordinal);

        /// <param name="isApiNamespace">Which declaring-type namespaces are readable; default <see cref="IsRevitDbNamespace"/>.</param>
        public MemberReadPolicy(Func<string?, bool>? isApiNamespace = null) => _isApiNamespace = isApiNamespace ?? IsRevitDbNamespace;

        /// <summary>The policy the Bridge uses.</summary>
        public static MemberReadPolicy Revit { get; } = new MemberReadPolicy();

        /// <summary>Autodesk.Revit.DB or a sub-namespace (Autodesk.Revit.DB.Architecture, ...); not ApplicationServices or UI.</summary>
        public static bool IsRevitDbNamespace(string? ns) =>
            ns != null && (ns == "Autodesk.Revit.DB" || ns.StartsWith("Autodesk.Revit.DB.", StringComparison.Ordinal));

        /// <summary>Why <paramref name="member"/> may not be read; null when the policy allows it.</summary>
        public string? RefusalReason(MemberInfo member)
        {
            var declaring = member.DeclaringType;
            if (declaring == null || !_isApiNamespace(declaring.Namespace))
            {
                return "it is declared on " + (declaring?.FullName ?? "an unknown type") + ", not on a Revit DB type";
            }

            if (member.IsDefined(typeof(ObsoleteAttribute), true))
            {
                return "it is [Obsolete]";
            }

            var denied = DeniedPrefix(member.Name);
            if (denied != null)
            {
                return "its name starts with '" + denied + "' (a member that could change the model or the session is never called)";
            }

            switch (member)
            {
                case PropertyInfo p:
                    var getter = p.GetGetMethod(false);
                    if (getter == null)
                    {
                        return "it has no public getter";
                    }

                    if (getter.IsStatic)
                    {
                        return "it is static";
                    }

                    if (p.GetIndexParameters().Length > 0)
                    {
                        return "it takes arguments (indexed property)";
                    }

                    if (getter.IsDefined(typeof(ObsoleteAttribute), true))
                    {
                        return "it is [Obsolete]";
                    }

                    return IsGeometry(p.PropertyType) ? "it returns geometry (out of scope)" : null;
                case MethodInfo m:
                    if (m.IsStatic)
                    {
                        return "it is static";
                    }

                    if (m.IsSpecialName)
                    {
                        return "it is a property accessor or operator (use the property name)";
                    }

                    if (m.ContainsGenericParameters)
                    {
                        return "it is generic";
                    }

                    if (m.GetParameters().Length > 0)
                    {
                        return "it takes arguments (only BoundingBox(owner|active) does, as a fixed descriptor)";
                    }

                    if (m.ReturnType == typeof(void))
                    {
                        return "it returns nothing (an action, not a value)";
                    }

                    if (m.ReturnType.IsByRef || m.ReturnType.IsPointer)
                    {
                        return "it returns a reference or pointer";
                    }

                    if (!HasQueryPrefix(m.Name))
                    {
                        return "only methods named Get*/Is*/Has*/Can* are called";
                    }

                    return IsGeometry(m.ReturnType) ? "it returns geometry (out of scope)" : null;
                default:
                    return "only properties and methods are read";
            }
        }

        /// <summary>
        /// Finds a member by name (case-insensitive; exact case first, then the most derived declaring type that the policy
        /// allows; a property redeclared without a public getter falls back to the nearest base declaration with one).
        /// Methods with arguments, setters and every refused member are reported as refused, never invoked.
        /// </summary>
        public MemberLookup Find(Type type, string name) =>
            _lookups.GetOrAdd(type.AssemblyQualifiedName + "|" + name, _ => FindUncached(type, name));

        /// <summary>Every member the policy allows on <paramref name="type"/>, one per name and kind, sorted by name.</summary>
        public IReadOnlyList<MemberInfo> ReadableMembers(Type type) => _readable.GetOrAdd(type, t =>
            Candidates(t, null)
                .Where(m => RefusalReason(m) == null)
                .GroupBy(m => (m is PropertyInfo ? "p:" : "m:") + m.Name)
                .Select(g => g.OrderByDescending(m => Depth(m.DeclaringType)).First())
                .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(m => m is PropertyInfo ? 0 : 1)
                .ToList());

        /// <summary>The type a member returns.</summary>
        public static Type ValueType(MemberInfo member) => member is PropertyInfo p ? p.PropertyType : ((MethodInfo)member).ReturnType;

        /// <summary>Short readable type name: <c>IList&lt;ElementId&gt;</c>, <c>XYZ</c>, <c>int?</c>.</summary>
        public static string TypeName(Type t)
        {
            var under = Nullable.GetUnderlyingType(t);
            if (under != null)
            {
                return TypeName(under) + "?";
            }

            if (t.IsArray)
            {
                return TypeName(t.GetElementType()!) + "[]";
            }

            if (!t.IsGenericType)
            {
                return t.Name;
            }

            var name = t.Name;
            var tick = name.IndexOf('`');
            return (tick > 0 ? name.Substring(0, tick) : name) + "<" + string.Join(", ", t.GetGenericArguments().Select(TypeName)) + ">";
        }

        /// <summary>The part of the policy that needs only a name, to check a whole API from its metadata.</summary>
        internal static bool AllowsName(string name, bool isMethod) => DeniedPrefix(name) == null && (!isMethod || HasQueryPrefix(name));

        private static string? DeniedPrefix(string name)
        {
            foreach (var p in DeniedPrefixes)
            {
                if (StartsWithWord(name, p))
                {
                    return p;
                }
            }

            return null;
        }

        private static bool HasQueryPrefix(string name) => QueryPrefixes.Any(p => StartsWithWord(name, p));

        /// <summary>Starts with <paramref name="word"/> at a PascalCase word boundary: "SetValue", "Set_X", "Set" — not "Settings".</summary>
        private static bool StartsWithWord(string name, string word)
        {
            if (!name.StartsWith(word, StringComparison.Ordinal))
            {
                return false;
            }

            if (name.Length == word.Length)
            {
                return true;
            }

            var next = name[word.Length];
            return char.IsUpper(next) || char.IsDigit(next) || next == '_';
        }

        private static int Depth(Type? t)
        {
            var depth = 0;
            for (var b = t; b != null; b = b.BaseType)
            {
                depth++;
            }

            return depth;
        }

        private static IEnumerable<MemberInfo> Candidates(Type type, string? name)
        {
            var props = type.GetProperties(InstanceMembers)
                .Where(p => name == null || string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                .ToList();

            // A redeclaration without a public getter hides the base property from GetProperties (ElementType.Name has only
            // a setter over Element.Name): offer the nearest base declaration that has one. It is a candidate like any other,
            // so the policy still decides, and the reader only ever calls getters.
            var getterless = props
                .GroupBy(p => p.Name, StringComparer.Ordinal)
                .Where(g => g.All(p => p.GetGetMethod(false) == null))
                .Select(g => g.Key)
                .ToList();
            foreach (var hidden in getterless)
            {
                var declaration = NearestDeclarationWithGetter(type, hidden);
                if (declaration != null)
                {
                    props.Add(declaration);
                }
            }

            IEnumerable<MemberInfo> methods = type.GetMethods(InstanceMembers)
                .Where(m => name == null || string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
            return props.Cast<MemberInfo>().Concat(methods);
        }

        /// <summary>The property named <paramref name="name"/> with a public getter declared closest to <paramref name="type"/>.</summary>
        private static PropertyInfo? NearestDeclarationWithGetter(Type type, string name)
        {
            for (var t = type; t != null; t = t.BaseType)
            {
                var declared = t.GetProperties(InstanceMembers | BindingFlags.DeclaredOnly)
                    .Where(p => string.Equals(p.Name, name, StringComparison.Ordinal) && p.GetGetMethod(false) != null)
                    .OrderBy(p => p.GetIndexParameters().Length)
                    .FirstOrDefault();
                if (declared != null)
                {
                    return declared;
                }
            }

            return null;
        }

        private bool IsGeometry(Type t) => IsGeometry(t, 0);

        private bool IsGeometry(Type t, int depth)
        {
            if (depth > 4)
            {
                return false;
            }

            if (t.IsArray && IsGeometry(t.GetElementType()!, depth + 1))
            {
                return true;
            }

            if (t.IsGenericType && t.GetGenericArguments().Any(a => IsGeometry(a, depth + 1)))
            {
                return true;
            }

            for (var b = t; b != null; b = b.BaseType)
            {
                if (_isApiNamespace(b.Namespace) && GeometryTypeNames.Contains(b.Name))
                {
                    return true;
                }
            }

            return false;
        }

        private MemberLookup FindUncached(Type type, string name)
        {
            var candidates = Candidates(type, name).ToList();
            if (candidates.Count == 0)
            {
                return new MemberLookup(null, null, null);
            }

            var allowed = candidates
                .Where(m => RefusalReason(m) == null)
                .OrderByDescending(m => string.Equals(m.Name, name, StringComparison.Ordinal))
                .ThenByDescending(m => Depth(m.DeclaringType))
                .FirstOrDefault();
            if (allowed != null)
            {
                return new MemberLookup(allowed, null, null);
            }

            // Report the most telling refusal: a parameterless overload before ones that take arguments.
            var refused = candidates
                .OrderByDescending(m => string.Equals(m.Name, name, StringComparison.Ordinal))
                .ThenBy(m => m is MethodInfo mi ? mi.GetParameters().Length : 0)
                .First();
            return new MemberLookup(null, refused, RefusalReason(refused));
        }
    }

    /// <summary>A per-call time budget for member paths, checked between evaluations (a started Revit call cannot be interrupted).</summary>
    public sealed class MemberPathBudget
    {
        private readonly Func<TimeSpan> _elapsed;

        public MemberPathBudget(TimeSpan limit, Func<TimeSpan>? elapsed = null)
        {
            Limit = limit;
            if (elapsed == null)
            {
                var sw = Stopwatch.StartNew();
                elapsed = () => sw.Elapsed;
            }

            _elapsed = elapsed;
        }

        public TimeSpan Limit { get; }

        public bool IsSpent => _elapsed() >= Limit;
    }

    /// <summary>A per-field failure raised by the walker or a host (descriptor, id resolution).</summary>
    public sealed class MemberPathFault : Exception
    {
        public MemberPathFault(string code, string message)
            : base(message) => Code = code;

        public string Code { get; }
    }

    /// <summary>Feet to millimetres and plane angles, for converters (pure arithmetic, no Revit UnitUtils needed).</summary>
    public static class MemberUnits
    {
        public const double MillimetresPerFoot = 304.8;

        /// <summary>
        /// Members whose plain number is known to be a length in feet. By type and name, because the name is not enough: the API does not say
        /// for every Width what it is in.
        /// </summary>
        internal static readonly HashSet<string> Lengths = new HashSet<string>(StringComparer.Ordinal)
        {
            "CompoundStructureLayer.Width", "CompoundStructure.GetWidth", "Wall.Width", "WallType.Width",
            "MEPSize.NominalDiameter", "MEPSize.InnerDiameter", "MEPSize.OuterDiameter",
        };

        internal static bool IsLength(MemberInfo? member) => member != null && Lengths.Contains(member.DeclaringType?.Name + "." + member.Name);

        /// <summary>Internal units (feet) rounded like the other Bridge coordinates (6 decimals).</summary>
        public static double Feet(double feet) => Math.Round(feet, 6);

        /// <summary>Feet to millimetres, rounded to 3 decimals (micrometre).</summary>
        public static double Mm(double feet) => Math.Round(feet * MillimetresPerFoot, 3);

        /// <summary>Angle of the direction (x, y) from the X axis in degrees, in (-180, 180], rounded to 6 decimals.</summary>
        public static double RotationDeg(double x, double y)
        {
            var deg = Math.Round(Math.Atan2(y, x) * 180.0 / Math.PI, 6);
            return deg == -180.0 ? 180.0 : deg;
        }
    }

    /// <summary>One entry of an <c>@*</c> listing.</summary>
    internal sealed class MemberEntry
    {
        public MemberEntry(string name, string kind, string type)
        {
            Name = name;
            Kind = kind;
            Type = type;
        }

        public string Name { get; }

        /// <summary>property, method or descriptor.</summary>
        public string Kind { get; }

        public string Type { get; }

        public WireObject ToWire() => new WireObject { { "name", Name }, { "kind", Kind }, { "type", Type } };
    }

    /// <summary>
    /// The API-specific part of the walker: hand-written descriptors (members that need an argument), id resolution in the
    /// middle of a path, and converters for API values. The base class knows no API type.
    /// </summary>
    internal abstract class MemberHost
    {
        /// <summary>Reads a hand-written descriptor such as <c>BoundingBox(owner)</c>; false when <paramref name="segment"/> is not one for this target.</summary>
        public virtual bool TryDescriptor(object target, MemberSegment segment, out object? value)
        {
            value = null;
            return false;
        }

        /// <summary>The descriptors listed by <c>@*</c> for this target.</summary>
        public virtual IEnumerable<MemberEntry> Descriptors(object target) => Enumerable.Empty<MemberEntry>();

        /// <summary>
        /// When <paramref name="value"/> is an element id, resolves it to its element (an id in the middle of a path) and
        /// returns true; <paramref name="resolved"/> is null when the id is invalid or not in the document (a host may
        /// instead throw <see cref="MemberPathFault"/> with a more specific message).
        /// </summary>
        public virtual bool TryResolveId(object value, out object? resolved)
        {
            resolved = value;
            return false;
        }

        /// <summary>An element or an element id: a path does not go through a list of these, they are queried on their own.</summary>
        public virtual bool IsElement(Type type) => false;

        /// <summary>Why a member that the policy allows must not be asked for just now on this object; null when it may.</summary>
        public virtual string? WhyNotNow(object target, MemberInfo member) => null;

        /// <summary>Converts an API value (XYZ, BoundingBoxXYZ, ElementId, ...) to wire values; false when not an API value it knows.</summary>
        public virtual bool TryConvert(object value, MemberPathReader reader, int depth, out object? converted)
        {
            converted = null;
            return false;
        }
    }

    /// <summary>
    /// Evaluates member paths against one root object (an element) with a policy, a host and a time budget. Output per
    /// field: <c>{value, type}</c>, <c>{class, members, total, truncated}</c> for a listing, or <c>{error:{code, message}}</c>.
    /// Never opens a transaction, never calls a setter, never calls a member the policy refuses.
    /// </summary>
    internal sealed class MemberPathReader
    {
        public const int MaxItems = 50;
        public const int MaxListedMembers = 200;
        public const int MaxDepth = 3;
        private const int MaxMessage = 300;
        private const string ObjectHint = "append .* to list its members";

        private readonly MemberReadPolicy _policy;
        private readonly MemberHost _host;
        private readonly MemberPathBudget _budget;
        private readonly Dictionary<string, KeyValuePair<MemberPath?, string?>> _parsed = new Dictionary<string, KeyValuePair<MemberPath?, string?>>(StringComparer.Ordinal);

        public MemberPathReader(MemberReadPolicy policy, MemberHost host, MemberPathBudget budget)
        {
            _policy = policy;
            _host = host;
            _budget = budget;
        }

        public static WireObject Error(string code, string message) =>
            new WireObject { { "error", new WireObject { { "code", code }, { "message", Clip(message) } } } };

        /// <summary>Reads the field <paramref name="text"/> (an '@' path) on <paramref name="root"/>; parses each distinct text once.</summary>
        public WireObject Read(object root, string text)
        {
            if (!_parsed.TryGetValue(text, out var parsed))
            {
                var path = MemberPath.TryParse(text, out var error);
                parsed = new KeyValuePair<MemberPath?, string?>(path, error);
                _parsed[text] = parsed;
            }

            return parsed.Key == null ? Error(MemberPathErrors.InvalidPath, parsed.Value ?? "Invalid member path.") : Read(root, parsed.Key);
        }

        public WireObject Read(object root, MemberPath path)
        {
            try
            {
                return Walk(root, path, 0);
            }
            catch (Exception ex)
            {
                var fault = FaultOf(ex, path);
                return Error(fault.Code, fault.Message);
            }
        }

        /// <summary>What went wrong with one field: a fault of the walker, or what the Revit call threw.</summary>
        private static MemberPathFault FaultOf(Exception ex, MemberPath path)
        {
            if (ex is MemberPathFault fault)
            {
                return fault;
            }

            // Also a Revit call inside a descriptor or converter: it is reported for this field only.
            var inner = ex is TargetInvocationException { InnerException: { } cause } ? cause : ex;
            return new MemberPathFault(MemberPathErrors.Threw, "'" + path.Text + "' threw " + inner.GetType().Name + ": " + inner.Message);
        }

        /// <summary>Evaluates the segments of <paramref name="path"/> from <paramref name="index"/> on.</summary>
        private WireObject Walk(object current, MemberPath path, int index)
        {
            MemberInfo? member = null;
            for (var i = index; i < path.Segments.Count; i++)
            {
                EnsureBudget();
                if (i > 0)
                {
                    current = StepInto(current, path, i);
                    if (Items(current, path.Segments[i].Name) is { } items)
                    {
                        return Each(items, path, i);
                    }
                }

                current = Evaluate(current, path, i, out member)
                    ?? throw new MemberPathFault(MemberPathErrors.Null, "'" + path.Prefix(i + 1).TrimEnd('.') + "' is null.");
            }

            EnsureBudget();
            if (path.ListMembers)
            {
                current = path.Segments.Count > 0 ? StepInto(current, path, path.Segments.Count) : current;
                return List(Items(current, null)?.Cast<object?>().FirstOrDefault(i => i != null) ?? current);
            }

            var value = Convert(current, 0);
            var o = new WireObject
            {
                { "value", member != null && MemberDirection.Is(member.Name) ? MemberDirection.Of(value) : value },
                { "type", MemberReadPolicy.TypeName(current.GetType()) },
            };
            if (current is double unknown && !QueryValue.IsFinite(unknown))
            {
                (o["value"], o["note"]) = (null, "not calculated: Revit has no finite number for it");
            }
            else if (current is double number)
            {
                o["unit"] = QueryValue.Internal; // Revit gives a number and no unit: 0.656 is a wall of 200 mm
                if (MemberUnits.IsLength(member))
                {
                    o["mm"] = MemberUnits.Mm(number);
                }
            }

            return o;
        }

        /// <summary>
        /// The value of each item of a list, for a path that goes on behind it: GetLayers.Width is [20, 115, 15]. Every item keeps its place:
        /// without a value it is null, one that cannot be read is an error of its own. When no item can be read, the field is one error.
        /// </summary>
        private WireObject Each(IEnumerable sequence, MemberPath path, int index)
        {
            var values = new List<object?>();
            var lengths = new List<object?>();
            WireObject? read = null;
            MemberPathFault? failed = null;
            var known = (sequence as ICollection)?.Count;
            var count = 0;
            foreach (var item in sequence)
            {
                count++;
                if (values.Count == MaxItems)
                {
                    if (known != null)
                    {
                        break;
                    }

                    continue; // only counted
                }

                object? value = null;
                object? length = null;
                try
                {
                    if (item != null)
                    {
                        var one = Walk(item, path, index);
                        if (path.ListMembers)
                        {
                            return one; // the items of a list have the same members
                        }

                        read = one["type"] is string ? one : read;
                        value = one["value"];
                        length = one["mm"];
                    }
                }
                catch (Exception ex) when (!(ex is MemberPathFault { Code: MemberPathErrors.NotAllowed or MemberPathErrors.BudgetExceeded or MemberPathErrors.Calculating }))
                {
                    var fault = FaultOf(ex, path);
                    if (fault.Code != MemberPathErrors.Null)
                    {
                        failed ??= fault;
                        value = length = Error(fault.Code, fault.Message);
                    }
                }

                values.Add(value);
                lengths.Add(length);
            }

            if (read == null && failed != null)
            {
                throw failed;
            }

            var o = new WireObject { { "value", values }, { "type", read == null ? "List" : "List<" + read["type"] + ">" } };
            if (read?["unit"] is { } unit)
            {
                o["unit"] = unit;
            }

            if (read?["mm"] != null)
            {
                o["mm"] = lengths;
            }

            count = known ?? count;
            if (count > values.Count)
            {
                o["count"] = count;
                o["truncated"] = true;
            }

            return o;
        }

        /// <summary>
        /// The list to go through when <paramref name="value"/> is one of plain API objects and has no member <paramref name="name"/> of its own
        /// (ConnectorSet has Size); else null. A list of elements is none: those are queried by their category.
        /// </summary>
        private IEnumerable? Items(object value, string? name)
        {
            if (value is string || !(value is IEnumerable sequence) || _host.IsElement(value.GetType()) ||
                (name == null ? _policy.ReadableMembers(value.GetType()).Count > 0 : _policy.Find(value.GetType(), name).Exists))
            {
                return null;
            }

            var item = sequence.Cast<object?>().FirstOrDefault(i => i != null)?.GetType()
                ?? value.GetType().GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];
            return item != null && _host.IsElement(item) ? null : sequence;
        }

        /// <summary>Converts any value read by a path to wire values (host converters first). Used by hosts for nested values.</summary>
        public object? Convert(object? value, int depth)
        {
            switch (value)
            {
                case null:
                    return null;
                case string s:
                    return s;
                case bool _:
                case int _:
                case long _:
                case double _:
                case float _:
                case decimal _:
                case short _:
                case ushort _:
                case byte _:
                case sbyte _:
                case uint _:
                case ulong _:
                case DateTime _:
                case DateTimeOffset _:
                    return value;
                case char c:
                    return c.ToString();
                case Guid g:
                    return g.ToString("D");
                case Enum e:
                    return e.ToString();
            }

            if (_host.TryConvert(value, this, depth, out var converted))
            {
                return converted;
            }

            if (value is IEnumerable sequence)
            {
                return depth >= MaxDepth
                    ? new WireObject { { "class", MemberReadPolicy.TypeName(value.GetType()) }, { "hint", "nested too deep; read it with its own path" } }
                    : ConvertList(sequence, depth);
            }

            return new WireObject { { "class", MemberReadPolicy.TypeName(value.GetType()) }, { "hint", ObjectHint } };
        }

        private static string Clip(string s) => s.Length <= MaxMessage ? s : s.Substring(0, MaxMessage) + "...";

        private void EnsureBudget()
        {
            if (_budget.IsSpent)
            {
                throw new MemberPathFault(
                    MemberPathErrors.BudgetExceeded,
                    "The member-path time budget for this call (" + (int)_budget.Limit.TotalSeconds + " s) is used up; ask fewer '@' fields or fewer elements (limit, filters).");
            }
        }

        private object StepInto(object current, MemberPath path, int index)
        {
            if (!_host.TryResolveId(current, out var resolved))
            {
                return current;
            }

            return resolved ?? throw new MemberPathFault(MemberPathErrors.Null, "'" + path.Prefix(index).TrimEnd('.') + "' resolves to no element.");
        }

        /// <param name="member">What was read; null for a descriptor.</param>
        private object? Evaluate(object target, MemberPath path, int index, out MemberInfo? member)
        {
            var segment = path.Segments[index];
            member = null;
            if (_host.TryDescriptor(target, segment, out var described))
            {
                return described;
            }

            var typeName = MemberReadPolicy.TypeName(target.GetType());
            if (segment.Argument != null)
            {
                throw new MemberPathFault(MemberPathErrors.NotFound, segment + " is only available on elements, not on " + typeName + ".");
            }

            var lookup = _policy.Find(target.GetType(), segment.Name);
            if (!lookup.Exists)
            {
                throw new MemberPathFault(
                    MemberPathErrors.NotFound,
                    typeName + " has no member '" + segment.Name + "' (at '" + path.Prefix(index + 1).TrimEnd('.') + "'). List the readable ones with '" + path.Prefix(index) + "*'.");
            }

            if (!lookup.Found)
            {
                throw new MemberPathFault(
                    MemberPathErrors.NotAllowed,
                    typeName + "." + lookup.Refused!.Name + " is not read: " + lookup.Refusal + ". Member paths read only properties and Get/Is/Has/Can methods without arguments.");
            }

            // Properties are read through their getter only (the policy allowed none without one); a setter is never called.
            member = lookup.Member;
            if (_host.WhyNotNow(target, member!) is { } why)
            {
                throw new MemberPathFault(MemberPathErrors.Calculating, why);
            }

            var method = lookup.Member is PropertyInfo p ? p.GetGetMethod(false)! : (MethodInfo)lookup.Member!;
            return method.Invoke(target, Array.Empty<object>());
        }

        private WireObject List(object target)
        {
            var entries = _host.Descriptors(target).ToList();
            entries.AddRange(_policy.ReadableMembers(target.GetType())
                .Select(m => new MemberEntry(m.Name, m is PropertyInfo ? "property" : "method", MemberReadPolicy.TypeName(MemberReadPolicy.ValueType(m)))));
            return new WireObject
            {
                { "class", MemberReadPolicy.TypeName(target.GetType()) },
                { "members", entries.Take(MaxListedMembers).Select(e => (object?)e.ToWire()).ToList() },
                { "total", entries.Count },
                { "truncated", entries.Count > MaxListedMembers },
            };
        }

        private WireObject ConvertList(IEnumerable sequence, int depth)
        {
            // A set of the Revit API (ConnectorSet) is no ICollection: its items are counted, also those that are not listed.
            var items = new List<object?>();
            var known = (sequence as ICollection)?.Count;
            var count = 0;
            foreach (var item in sequence)
            {
                count++;
                if (items.Count < MaxItems)
                {
                    items.Add(Convert(item, depth + 1));
                }
                else if (known != null)
                {
                    break;
                }
            }

            count = known ?? count;
            return new WireObject { { "items", items }, { "count", count }, { "truncated", count > items.Count } };
        }
    }
}
