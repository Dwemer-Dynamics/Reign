using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Reign.Client.Dialogue.UI
{
    // The caller supplies only authorized names and public identity qualifiers.
    internal sealed class ReignSightingPicker
    {
        internal sealed class Person
        {
            internal Person(string id, string name, string qualifier)
            {
                Id = id;
                Name = name;
                Qualifier = qualifier;
            }

            internal string Id { get; }
            internal string Name { get; }
            internal string Qualifier { get; }
        }

        internal sealed class Row
        {
            internal Row(Person person, string detail, bool selectable)
            {
                Person = person;
                Detail = detail;
                Selectable = selectable;
            }

            internal Person Person { get; }
            internal string Detail { get; }
            internal bool Selectable { get; }
        }

        private readonly List<Row> _rows = new List<Row>();

        internal ReignSightingPicker(IEnumerable<Person> people)
        {
            var labels = StringComparer.CurrentCultureIgnoreCase;
            foreach (var namesakes in people.GroupBy(person => person.Name, labels).OrderBy(group => group.Key, labels))
            {
                if (namesakes.Count() == 1)
                {
                    _rows.Add(new Row(namesakes.Single(), "", true));
                    continue;
                }

                foreach (var qualifiers in namesakes.GroupBy(person => person.Qualifier, labels).OrderBy(group => group.Key, labels))
                {
                    bool selectable = qualifiers.Key.Length > 0 && qualifiers.Count() == 1;
                    _rows.Add(new Row(qualifiers.First(), qualifiers.Key, selectable));
                }
            }
        }

        internal IEnumerable<Row> Find(string query)
        {
            query = query.Trim();
            var compare = CultureInfo.CurrentCulture.CompareInfo;
            const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
            return _rows.Where(row => query.Length == 0 || compare.IndexOf(row.Person.Name, query, options) >= 0);
        }
    }

    internal sealed class ReignSightingDraft
    {
        private readonly string _subjectId;
        private readonly string _sentence;
        private readonly object _campaign;

        internal ReignSightingDraft(string subjectId, string sentence, object campaign)
        {
            _subjectId = subjectId;
            _sentence = sentence;
            _campaign = campaign;
        }

        internal bool TryCapture(string text, object campaign, out string subjectId)
        {
            subjectId = null!;
            if (!string.Equals(text, _sentence, StringComparison.Ordinal)) return true;
            if (_campaign == null || !ReferenceEquals(campaign, _campaign)) return false;
            subjectId = _subjectId;
            return true;
        }
    }
}
