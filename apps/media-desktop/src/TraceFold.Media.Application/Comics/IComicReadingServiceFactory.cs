namespace TraceFold.Media.Application.Comics;

/// <summary>Creates a fresh immutable selected-space binding for one reading workspace.</summary>
public interface IComicReadingServiceFactory
{
    Task<ComicReadingService> CreateAsync(CancellationToken cancellationToken);
}
