namespace RevitAgent.Contracts.Bridge.Checks
{
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>The rule openings of model_check lod, for what the penetration check could not follow.</summary>
    internal static class LodOpenings
    {
        /// <summary>
        /// Why nobody can tell whether the runs that were not followed (flexible, bent, of unknown size) pass a host as they should. Null when none of
        /// them touches it: one that goes through a hole without touching its edge does no harm.
        /// </summary>
        /// <param name="runs">The runs without a straight body, with their surfaces.</param>
        public static string? NotFollowed(TriMesh host, IEnumerable<Neighbour> runs)
        {
            var close = host.Around is { } box ? runs.Where(r => r.Box.Overlaps(box)).ToList() : new List<Neighbour>();
            if (close.Count == 0)
            {
                return null;
            }

            var contact = Contacts.Nearest(host, close, 0);
            return contact.Gap <= 0 ? "run " + contact.By!.Id + " touches it or goes through it, and could not be followed (flexible, bent or of unknown size)"
                : contact.Unclear is { } id ? Equals(id, Contact.OwnBody) ? Contact.OwnBody + " could not be turned into a whole surface, and a run that could not be followed is near" : "run " + id + " is in its box, has no surface and could not be followed" : null;
        }
    }
}
