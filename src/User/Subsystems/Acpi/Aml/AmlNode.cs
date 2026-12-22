#nullable enable
using System.Collections.Generic;

namespace DotKernel.AcpiSubsystem.Aml
{
    /// <summary>A name in the namespace, its object, and the names under it in the order they were made.</summary>
    internal sealed class AmlNode
    {
        private readonly List<AmlNode> _children = new List<AmlNode>();

        public AmlNode(uint name, AmlNode? parent, AmlObject? value)
        {
            Name = name;
            Parent = parent;
            Object = value;
        }

        public uint Name { get; }

        /// <summary>Null for the root, and once the name is removed.</summary>
        public AmlNode? Parent { get; private set; }

        public AmlObject? Object { get; set; }

        /// <summary>The name this one is another name for.</summary>
        public AmlNode? AliasOf { get; set; }

        public bool IsRemoved { get; private set; }

        public AmlType Type => Object == null ? AmlType.Uninitialized : Object.Type;

        public int ChildCount => _children.Count;

        public AmlNode Child(int index) => _children[index];

        public AmlNode? Find(uint name)
        {
            for (var i = 0; i < _children.Count; i++)
            {
                if (_children[i].Name == name)
                    return _children[i];
            }

            return null;
        }

        public AmlNode? Find(string name) => Find(AmlPath.Segment(name));

        /// <summary>A new name under this one; the caller has checked that it is free.</summary>
        public AmlNode Add(uint name, AmlObject? value)
        {
            var node = new AmlNode(name, this, value);
            _children.Add(node);
            return node;
        }

        /// <summary>Takes the name, and with it what is under it, out of the namespace.</summary>
        public void Remove()
        {
            if (Parent == null)
                return;
            Parent._children.Remove(this);
            Parent = null;
            IsRemoved = true;
        }

        /// <summary>The full name, such as <c>\_SB_.PCI0</c>.</summary>
        public override string ToString()
        {
            var path = string.Empty;
            for (var node = this; node != null && node.Name != 0; node = node.Parent)
                path = AmlPath.Text(node.Name) + (path.Length == 0 ? string.Empty : "." + path);
            return "\\" + path;
        }
    }

    /// <summary>The namespace: the predefined names, and how a name is found (ACPI 6.x, "ACPI Namespace").</summary>
    internal sealed class AmlNamespace
    {
        public AmlNamespace()
        {
            foreach (var scope in new[] { "_GPE", "_PR_", "_SB_", "_SI_", "_TZ_" })
                Root.Add(AmlPath.Segment(scope), new AmlScopeObject(scope is "_SB_" or "_TZ_" ? AmlType.Device : AmlType.Scope));
            Root.Add(AmlPath.Segment("_REV"), new AmlInteger(2));
            Root.Add(AmlPath.Segment("_OS_"), new AmlString("Microsoft Windows NT"));
            Root.Add(AmlPath.Segment("_GL_"), new AmlMutex(0));
        }

        public AmlNode Root { get; } = new AmlNode(0, null, new AmlScopeObject(AmlType.Scope));

        /// <summary>Whether <paramref name="node"/> is <c>\_SB</c> or <c>\_TZ</c>, which count as devices but are not hardware.</summary>
        public bool IsPredefined(AmlNode node) => node.Parent == Root && AmlPath.Text(node.Name) is ("_SB_" or "_TZ_");

        /// <summary>The node <paramref name="path"/> names from <paramref name="scope"/>, through any alias; null when there is none.</summary>
        public AmlNode? Find(AmlPath path, AmlNode scope)
        {
            if (path.IsSearched)
            {
                for (var at = scope; at != null; at = at.Parent)
                {
                    var found = at.Find(path.Segments[0]);
                    if (found != null)
                        return found.AliasOf ?? found;
                }

                return null;
            }

            var node = Start(path, scope);
            for (var i = 0; node != null && i < path.Segments.Length; i++)
            {
                node = node.Find(path.Segments[i]);
                node = node?.AliasOf ?? node;
            }

            return node;
        }

        /// <summary>Where <paramref name="path"/>'s last segment is to be made; null when the way there does not exist.</summary>
        public AmlNode? FindParent(AmlPath path, AmlNode scope)
        {
            var node = Start(path, scope);
            for (var i = 0; node != null && i < path.Segments.Length - 1; i++)
            {
                // Unlike a single name, a path's first segment is not searched for.
                node = node.Find(path.Segments[i]);
                node = node?.AliasOf ?? node;
            }

            return node;
        }

        private AmlNode? Start(AmlPath path, AmlNode scope)
        {
            if (path.IsFromRoot)
                return Root;
            AmlNode? node = scope;
            for (var i = 0; node != null && i < path.Parents; i++)
                node = node.Parent;
            return node;
        }
    }
}
