using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Client.Contracts;
using AgencyHub.Modules.Client.Domain;
using AgencyHub.Modules.Client.Infrastructure;
using AgencyHub.Modules.Customization.Contracts;
using AgencyHub.Modules.Project.Contracts;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Pagination;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Client.Application;

/// <param name="Page">1-based page.</param>
/// <param name="PageSize">Items per page.</param>
/// <param name="Search">Name contains.</param>
/// <param name="Status">Client status.</param>
/// <param name="FieldKey">Custom field key to filter by (needs <paramref name="FieldValue"/>).</param>
/// <param name="FieldValue">Wanted custom field value.</param>
internal sealed record ClientListQuery(int? Page, int? PageSize, string? Search, ClientStatus? Status, string? FieldKey = null, string? FieldValue = null);

internal sealed record CreateClientRequest(string Name, string? ContactName, string? ContactEmail, string? Notes);

internal sealed record UpdateClientRequest(string Name, string? ContactName, string? ContactEmail, string? Notes, ClientStatus Status);

internal sealed record ClientResponse(
    Guid Id,
    string Name,
    string? ContactName,
    string? ContactEmail,
    string? Notes,
    ClientStatus Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc);

internal sealed class CreateClientRequestValidator : AbstractValidator<CreateClientRequest>
{
    public CreateClientRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Domain.Client.NameMaxLength);
        RuleFor(x => x.ContactName).MaximumLength(Domain.Client.ContactNameMaxLength);
        RuleFor(x => x.ContactEmail).EmailAddress().MaximumLength(Domain.Client.ContactEmailMaxLength)
            .When(x => !string.IsNullOrWhiteSpace(x.ContactEmail));
        RuleFor(x => x.Notes).MaximumLength(Domain.Client.NotesMaxLength);
    }
}

internal sealed class UpdateClientRequestValidator : AbstractValidator<UpdateClientRequest>
{
    public UpdateClientRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Domain.Client.NameMaxLength);
        RuleFor(x => x.ContactName).MaximumLength(Domain.Client.ContactNameMaxLength);
        RuleFor(x => x.ContactEmail).EmailAddress().MaximumLength(Domain.Client.ContactEmailMaxLength)
            .When(x => !string.IsNullOrWhiteSpace(x.ContactEmail));
        RuleFor(x => x.Notes).MaximumLength(Domain.Client.NotesMaxLength);
        RuleFor(x => x.Status).IsInEnum();
    }
}

internal sealed class ClientListQueryValidator : AbstractValidator<ClientListQuery>
{
    public ClientListQueryValidator()
    {
        RuleFor(x => x.Search).MaximumLength(100);
        RuleFor(x => x.Status).IsInEnum().When(x => x.Status.HasValue);
        RuleFor(x => x.FieldKey).MaximumLength(60);
        RuleFor(x => x.FieldValue).MaximumLength(200);
    }
}

/// <remarks>All queries go through the tenant query filter: other agencies' clients behave as non-existent (404).</remarks>
internal sealed class ClientService
{
    private readonly ClientModuleDbContext _db;
    private readonly IProjectDirectory _projects;
    private readonly IValidator<CreateClientRequest> _createValidator;
    private readonly IValidator<UpdateClientRequest> _updateValidator;
    private readonly IValidator<ClientListQuery> _listValidator;
    private readonly IEnumerable<IClientReferenceCheck> _referenceChecks;
    private readonly IEnumerable<ICustomFieldFinder> _fieldFinders;
    private readonly IEnumerable<ICustomValueCleaner> _valueCleaners;

    public ClientService(
        ClientModuleDbContext db,
        IProjectDirectory projects,
        IValidator<CreateClientRequest> createValidator,
        IValidator<UpdateClientRequest> updateValidator,
        IValidator<ClientListQuery> listValidator,
        IEnumerable<IClientReferenceCheck> referenceChecks,
        IEnumerable<ICustomFieldFinder> fieldFinders,
        IEnumerable<ICustomValueCleaner> valueCleaners)
    {
        _valueCleaners = valueCleaners;
        _fieldFinders = fieldFinders;
        _db = db;
        _projects = projects;
        _referenceChecks = referenceChecks;
        _createValidator = createValidator;
        _updateValidator = updateValidator;
        _listValidator = listValidator;
    }

    public async Task<PagedResult<ClientResponse>> ListAsync(ClientListQuery query, CancellationToken cancellationToken)
    {
        await _listValidator.ValidateAndThrowAsync(query, cancellationToken);

        var clients = _db.Clients.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim();
            clients = clients.Where(c => c.Name.Contains(search));
        }

        if (query.Status is { } status)
        {
            clients = clients.Where(c => c.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(query.FieldKey) && !string.IsNullOrWhiteSpace(query.FieldValue))
        {
            var finder = _fieldFinders.FirstOrDefault();
            var ids = finder is null
                ? new List<Guid>()
                : (await finder.FindAsync(CustomEntityTypes.Client, query.FieldKey.Trim(), query.FieldValue, cancellationToken)).ToList();
            clients = clients.Where(c => ids.Contains(c.Id));
        }

        return await clients
            .OrderBy(c => c.Name).ThenBy(c => c.Id)
            .Select(ToResponse)
            .ToPagedResultAsync(new PageRequest { Page = query.Page ?? 1, PageSize = query.PageSize ?? PageRequest.DefaultPageSize }, cancellationToken);
    }

    public async Task<ClientResponse> GetAsync(Guid id, CancellationToken cancellationToken) =>
        await _db.Clients.AsNoTracking().Where(c => c.Id == id).Select(ToResponse).SingleOrDefaultAsync(cancellationToken)
        ?? throw new NotFoundException("Client", id);

    public async Task<ClientResponse> CreateAsync(CreateClientRequest request, CancellationToken cancellationToken)
    {
        await _createValidator.ValidateAndThrowAsync(request, cancellationToken);
        var client = new Domain.Client(request.Name, request.ContactName, request.ContactEmail, request.Notes);
        _db.Clients.Add(client);
        await _db.SaveChangesAsync(cancellationToken);
        return MapResponse(client);
    }

    public async Task<ClientResponse> UpdateAsync(Guid id, UpdateClientRequest request, CancellationToken cancellationToken)
    {
        await _updateValidator.ValidateAndThrowAsync(request, cancellationToken);
        var client = await FindAsync(id, cancellationToken);
        client.Update(request.Name, request.ContactName, request.ContactEmail, request.Notes, request.Status);
        await _db.SaveChangesAsync(cancellationToken);
        return MapResponse(client);
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var client = await FindAsync(id, cancellationToken);
        if (await _projects.AnyForClientAsync(id, cancellationToken))
        {
            throw new ConflictException("The client has projects. Delete or move them first, or archive the client.");
        }

        foreach (var check in _referenceChecks)
        {
            if (await check.FindBlockingReferenceAsync(id, cancellationToken) is { } reason)
            {
                throw new ConflictException(reason);
            }
        }

        _db.Clients.Remove(client);
        await _db.SaveChangesAsync(cancellationToken);
        foreach (var cleaner in _valueCleaners)
        {
            await cleaner.RemoveAsync(CustomEntityTypes.Client, id, cancellationToken);
        }
    }

    /// <summary>Used by <see cref="IClientProvisioning"/> (CRM lead conversion); same validation as the API.</summary>
    public async Task<Guid> CreateForModuleAsync(string name, string? contactName, string? contactEmail, string? notes, CancellationToken cancellationToken) =>
        (await CreateAsync(new CreateClientRequest(name, contactName, contactEmail, notes), cancellationToken)).Id;

    private async Task<Domain.Client> FindAsync(Guid id, CancellationToken cancellationToken) =>
        await _db.Clients.SingleOrDefaultAsync(c => c.Id == id, cancellationToken)
        ?? throw new NotFoundException("Client", id);

    private static readonly System.Linq.Expressions.Expression<Func<Domain.Client, ClientResponse>> ToResponse = c =>
        new ClientResponse(c.Id, c.Name, c.ContactName, c.ContactEmail, c.Notes, c.Status, c.CreatedAtUtc, c.UpdatedAtUtc);

    private static readonly Func<Domain.Client, ClientResponse> MapResponse = ToResponse.Compile();
}
