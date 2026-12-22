using System.Collections.ObjectModel;
using TraceFold.Media.Desktop.Services;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Services;

public sealed class StableCollectionUpdaterTests
{
    [Fact]
    public void Unchanged_order_keeps_existing_instances_and_reports_no_change()
    {
        var first = new Item(1);
        var second = new Item(2);
        var target = new ObservableCollection<Item>([first, second]);

        bool changed = StableCollectionUpdater.ApplyById(
            target,
            [first, second],
            item => item.Id);

        Assert.False(changed);
        Assert.Same(first, target[0]);
        Assert.Same(second, target[1]);
    }

    [Fact]
    public void Add_remove_and_reorder_preserve_surviving_instances()
    {
        var first = new Item(1);
        var second = new Item(2);
        var third = new Item(3);
        var fourth = new Item(4);
        var target = new ObservableCollection<Item>([first, second, third]);

        bool changed = StableCollectionUpdater.ApplyById(
            target,
            [second, fourth, first],
            item => item.Id);

        Assert.True(changed);
        Assert.Equal([2, 4, 1], target.Select(item => item.Id));
        Assert.Same(second, target[0]);
        Assert.Same(first, target[2]);
        Assert.DoesNotContain(third, target);
    }

    private sealed record Item(int Id);
}
