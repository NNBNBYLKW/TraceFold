using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Infrastructure.LibraryLifecycle;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.LibraryLifecycle;

/// <summary>Production key state with memory resource tags only, not a root/OS grant.</summary>
public sealed class LibraryLifecycleContentUseRegistryPureTests
{
    private static Guid Id(int value) => Guid.Parse($"00000000-0000-0000-0000-{value:000000000000}");

    [Fact]
    public void Same_asset_or_case_equivalent_path_excludes_mutation_but_an_unrelated_asset_remains_independent()
    {
        var keys = new LibraryLifecycleHeldKeyState();
        object reading = new();
        Assert.True(keys.TryRead(reading, Id(1), "BOOK/PAGE.PNG"));
        Assert.False(keys.TryMutation(new object(), Id(1), "elsewhere"));
        Assert.False(keys.TryMutation(new object(), Id(2), "book/page.png"));
        Assert.True(keys.TryMutation(new object(), Id(3), "other/book.cbz"));
    }

    [Fact]
    public void Directory_asset_and_real_child_page_share_exclusion_without_lexical_prefix_false_positive()
    {
        var keys = new LibraryLifecycleHeldKeyState();
        object reading = new();
        Assert.True(keys.TryRead(reading, Id(1), "book/page.png"));
        Assert.False(keys.TryMutation(new object(), Id(2), "BOOK"));
        Assert.True(keys.TryMutation(new object(), Id(3), "book-other"));
    }

    [Fact]
    public void Held_mutation_excludes_new_reader_and_second_writer_until_that_exact_resource_releases()
    {
        var keys = new LibraryLifecycleHeldKeyState();
        object writing = new();
        Assert.True(keys.TryMutation(writing, Id(1), "same.cbz"));
        Assert.False(keys.TryRead(new object(), Id(1), "different"));
        Assert.False(keys.TryMutation(new object(), Id(2), "SAME.CBZ"));
        keys.MutationClosed(new object());
        Assert.False(keys.TryRead(new object(), Id(1), "same.cbz"));
        keys.MutationClosed(writing);
        Assert.True(keys.TryRead(new object(), Id(1), "same.cbz"));
    }

    [Fact]
    public void Unknown_close_keeps_its_resource_reservation_instead_of_counter_zero_success()
    {
        var keys = new LibraryLifecycleHeldKeyState();
        object reading = new();
        Assert.True(keys.TryRead(reading, Id(1), "same.cbz"));
        keys.ReadClosed(new object()); // A caller DTO/different tag cannot release the real owner.
        Assert.False(keys.TryMutation(new object(), Id(1), "same.cbz"));
        keys.ReadClosed(reading); // Production calls this only after actual underlying use close succeeds.
        Assert.True(keys.TryMutation(new object(), Id(1), "same.cbz"));
    }

    [Fact]
    public void Unbound_actual_work_is_unknown_for_all_mutations_until_its_real_resource_closes()
    {
        var keys = new LibraryLifecycleHeldKeyState();
        object unbound = new();
        Assert.True(keys.TryRead(unbound, null, null));
        Assert.True(keys.HasUnknownRead);
        Assert.False(keys.TryMutation(new object(), Id(9), "unrelated"));
        keys.ReadClosed(unbound);
        Assert.False(keys.HasUnknownRead);
        Assert.True(keys.TryMutation(new object(), Id(9), "unrelated"));
    }

    [Fact]
    public void Fully_decoded_memory_presentation_does_not_keep_a_source_reservation_after_actual_source_close()
    {
        var keys = new LibraryLifecycleHeldKeyState();
        object decodeStream = new();
        byte[] independentPixels = [1, 2, 3];
        Assert.True(keys.TryRead(decodeStream, Id(1), "thumb.png"));
        Assert.False(keys.TryMutation(new object(), Id(1), "thumb.png"));
        keys.ReadClosed(decodeStream);
        Assert.Equal(new byte[] { 1, 2, 3 }, independentPixels);
        Assert.True(keys.TryMutation(new object(), Id(1), "thumb.png"));
    }

    [Fact]
    public async Task All_five_producers_register_once_and_registry_close_rejects_a_sixth_registration_attempt()
    {
        var registry = new LibraryLifecycleContentUseRegistry();
        LibraryLifecycleContentProducer[] producers = Enum.GetValues<LibraryLifecycleContentProducer>();
        Assert.Equal(new[]
        {
            LibraryLifecycleContentProducer.ComicReader,
            LibraryLifecycleContentProducer.Preview,
            LibraryLifecycleContentProducer.Thumbnail,
            LibraryLifecycleContentProducer.AudioPlayer,
            LibraryLifecycleContentProducer.Ingest,
        }, producers);

        var registrations = new List<LibraryLifecycleContentUseRegistry.ProducerRegistration>();
        foreach (LibraryLifecycleContentProducer producer in producers)
            registrations.Add(registry.RegisterProducer(producer, new object()));
        LibraryLifecycleServiceException duplicate = Assert.Throws<LibraryLifecycleServiceException>(
            () => registry.RegisterProducer(LibraryLifecycleContentProducer.ComicReader, new object()));
        Assert.Equal(LibraryLifecycleCode.AccessUnknown, duplicate.Code);

        foreach (LibraryLifecycleContentUseRegistry.ProducerRegistration registration in registrations)
            await registration.DisposeAsync();

        registry.StopAccepting();
        LibraryLifecycleServiceException error = Assert.Throws<LibraryLifecycleServiceException>(
            () => registry.RegisterProducer(LibraryLifecycleContentProducer.ComicReader, new object()));
        Assert.Equal(LibraryLifecycleCode.AccessUnknown, error.Code);
    }

    [Fact]
    public void Shared_readers_remain_independent_until_each_exact_resource_is_explicitly_closed()
    {
        var keys = new LibraryLifecycleHeldKeyState();
        object firstReader = new();
        object secondReader = new();
        Assert.True(keys.TryRead(firstReader, Id(1), "book/page.png"));
        Assert.True(keys.TryRead(secondReader, Id(1), "book/page.png"));

        keys.ReadClosed(new object());
        Assert.False(keys.TryMutation(new object(), Id(1), "book/page.png"));
        keys.ReadClosed(firstReader);
        Assert.False(keys.TryMutation(new object(), Id(1), "book/page.png"));
        keys.ReadClosed(secondReader);
        Assert.True(keys.TryMutation(new object(), Id(1), "book/page.png"));
    }
}
