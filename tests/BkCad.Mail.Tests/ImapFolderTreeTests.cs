using BkCad.App.Mail;
using MailKit;

namespace BkCad.Mail.Tests;

public sealed class ImapFolderTreeTests
{
    private sealed record Node(string Path, string Name, FolderAttributes Attributes, Node[] Children);

    private static Task<List<ImapMailBackend.FolderInfo>> WalkAsync(
        Node root, int maxDepth = 4, Action<string>? visited = null)
    {
        return ImapMailBackend.WalkFolderTreeAsync(
            new[] { root },
            n => (n.Path, n.Name, n.Attributes),
            (n, _) =>
            {
                visited?.Invoke(n.Path);
                return Task.FromResult<IList<Node>>(n.Children);
            },
            maxDepth,
            CancellationToken.None);
    }

    private static Node Leaf(string path, FolderAttributes attrs = FolderAttributes.None) =>
        new(path, path[(path.LastIndexOf('/') + 1)..], attrs, Array.Empty<Node>());

    private static Node Parent(string path, FolderAttributes attrs, params Node[] children) =>
        new(path, path[(path.LastIndexOf('/') + 1)..], attrs, children);

    [Fact]
    public async Task SubfoldersAreListedWhenServerOmitsChildrenAttributes()
    {
        // Alibaba Mail does not advertise CHILDREN and reports no child
        // attribute at all, yet nested folders exist under the parent.
        var tree = Parent("", FolderAttributes.None,
            Parent("规则收件箱", FolderAttributes.None,
                Leaf("规则收件箱/ally"),
                Leaf("规则收件箱/Christina"),
                Leaf("规则收件箱/mike")),
            Leaf("其他邮件备份"),
            Leaf("INBOX", FolderAttributes.Inbox));

        var folders = await WalkAsync(tree);

        Assert.Equal(new[]
        {
            "规则收件箱", "其他邮件备份", "INBOX",
            "规则收件箱/ally", "规则收件箱/Christina", "规则收件箱/mike",
        }, folders.Select(f => f.Path));
        Assert.Equal(0, folders.Single(f => f.Path == "规则收件箱").Depth);
        Assert.Equal(1, folders.Single(f => f.Path == "规则收件箱/ally").Depth);
        Assert.Equal("ally", folders.Single(f => f.Path == "规则收件箱/ally").Name);
    }

    [Fact]
    public async Task ExplicitHasNoChildrenIsNotDescendedInto()
    {
        var tree = Parent("", FolderAttributes.None,
            Parent("archive", FolderAttributes.HasNoChildren, Leaf("archive/ghost")));
        var visited = new List<string>();

        var folders = await WalkAsync(tree, visited: visited.Add);

        Assert.Contains("archive", folders.Select(f => f.Path));
        Assert.DoesNotContain("archive", visited);
        Assert.DoesNotContain("archive/ghost", folders.Select(f => f.Path));
    }

    [Fact]
    public async Task HasChildrenDescendsAndNonExistentFoldersAreSkipped()
    {
        var tree = Parent("", FolderAttributes.None,
            Parent("parent", FolderAttributes.HasChildren, Leaf("parent/child", FolderAttributes.HasNoChildren)),
            Parent("ghost", FolderAttributes.NonExistent, Leaf("ghost/hidden")));
        var visited = new List<string>();

        var folders = await WalkAsync(tree, visited: visited.Add);

        Assert.Equal(new[] { "parent", "parent/child" }, folders.Select(f => f.Path));
        Assert.Equal(new[] { "", "parent" }, visited);
    }

    [Fact]
    public async Task TraversalStopsAtMaxDepth()
    {
        var tree = Parent("", FolderAttributes.None,
            Parent("a", FolderAttributes.None,
                Parent("a/b", FolderAttributes.None,
                    Leaf("a/b/c"))));

        var folders = await WalkAsync(tree, maxDepth: 2);

        Assert.Equal(new[] { "a", "a/b" }, folders.Select(f => f.Path));
        Assert.DoesNotContain("a/b/c", folders.Select(f => f.Path));
    }
}
