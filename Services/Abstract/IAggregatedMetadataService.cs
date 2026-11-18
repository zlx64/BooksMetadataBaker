namespace BooksMetadataBaker.Services.Abstract;

public interface IAggregatedMetadataService
{
    Task<Dictionary<string,string>> FetchMetadataAsync(string title, BookType type, CancellationToken ct = default);
}
