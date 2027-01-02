using Grpc.Core;
using Poc.Application.Authorization;
using Az = Authzed.Api.V1;
using Diff = Authzed.Api.V1.ReflectionSchemaDiff;

namespace Poc.Infrastructure.SpiceDb;

/// <summary><see cref="ISchemaStore"/> and <see cref="ISchemaWriter"/> over SpiceDB's schema service.</summary>
public sealed class SpiceDbSchemaStore(SpiceDbConnection connection) : ISchemaStore, ISchemaWriter
{
    public async Task WriteAsync(string schemaText, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(schemaText)) throw new ArgumentException("Schema text must not be empty.", nameof(schemaText));
        var request = new Az.WriteSchemaRequest { Schema = schemaText };
        await connection.RunAsync(
            "WriteSchema",
            deadline => connection.Schema.WriteSchemaAsync(request, deadline: deadline, cancellationToken: ct).ResponseAsync,
            ct).ConfigureAwait(false);
    }

    public Task<string?> ReadAsync(CancellationToken ct) =>
        connection.RunAsync<string?>("ReadSchema", async deadline =>
        {
            try
            {
                var response = await connection.Schema
                    .ReadSchemaAsync(new Az.ReadSchemaRequest(), deadline: deadline, cancellationToken: ct).ResponseAsync
                    .ConfigureAwait(false);
                return response.SchemaText;
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
            {
                return null;
            }
        }, ct);

    public Task<IReadOnlyList<ReflectedDefinition>> ReflectAsync(CancellationToken ct) =>
        connection.RunAsync<IReadOnlyList<ReflectedDefinition>>("ReflectSchema", async deadline =>
        {
            try
            {
                var response = await connection.Schema
                    .ReflectSchemaAsync(new Az.ReflectSchemaRequest { Consistency = SpiceDbConnection.FullyConsistent }, deadline: deadline, cancellationToken: ct)
                    .ResponseAsync.ConfigureAwait(false);
                return response.Definitions.Select(ToDefinition).ToList();
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
            {
                return [];
            }
        }, ct);

    public Task<IReadOnlyList<SchemaDifference>> CompareAsync(string schemaText, CancellationToken ct) =>
        connection.RunAsync<IReadOnlyList<SchemaDifference>>("DiffSchema", async deadline =>
        {
            var request = new Az.DiffSchemaRequest { ComparisonSchema = schemaText, Consistency = SpiceDbConnection.FullyConsistent };
            var response = await connection.Schema.DiffSchemaAsync(request, deadline: deadline, cancellationToken: ct).ResponseAsync.ConfigureAwait(false);
            return response.Diffs.Select(ToDifference).ToList();
        }, ct);

    public Task<IReadOnlyList<SchemaMember>> DependentsAsync(SchemaMember member, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(member);
        return connection.RunAsync<IReadOnlyList<SchemaMember>>("ComputablePermissions", async deadline =>
        {
            var request = new Az.ComputablePermissionsRequest
            {
                Consistency = SpiceDbConnection.FullyConsistent,
                DefinitionName = member.Type,
                RelationName = member.Name,
            };
            var response = await connection.Schema.ComputablePermissionsAsync(request, deadline: deadline, cancellationToken: ct).ResponseAsync.ConfigureAwait(false);
            return response.Permissions.Select(p => new SchemaMember(p.DefinitionName, p.RelationName)).ToList();
        }, ct);
    }

    private static SchemaDifference ToDifference(Diff diff) => diff.DiffCase switch
    {
        Diff.DiffOneofCase.DefinitionAdded => new(SchemaDifferenceKind.TypeAdded, diff.DefinitionAdded.Name, null,
            $"new type '{diff.DefinitionAdded.Name}'", ToDefinition(diff.DefinitionAdded)),
        Diff.DiffOneofCase.DefinitionRemoved => new(SchemaDifferenceKind.TypeRemoved, diff.DefinitionRemoved.Name, null,
            $"removed type '{diff.DefinitionRemoved.Name}'"),
        Diff.DiffOneofCase.DefinitionDocCommentChanged => new(SchemaDifferenceKind.CommentChanged, diff.DefinitionDocCommentChanged.Name, null,
            $"changed comment on type '{diff.DefinitionDocCommentChanged.Name}'"),

        Diff.DiffOneofCase.RelationAdded => OfRelation(SchemaDifferenceKind.RelationAdded, "new relation", diff.RelationAdded),
        Diff.DiffOneofCase.RelationRemoved => OfRelation(SchemaDifferenceKind.RelationRemoved, "removed relation", diff.RelationRemoved),
        Diff.DiffOneofCase.RelationDocCommentChanged => OfRelation(SchemaDifferenceKind.CommentChanged, "changed comment on relation", diff.RelationDocCommentChanged),
        Diff.DiffOneofCase.RelationSubjectTypeAdded => OfRelation(SchemaDifferenceKind.Other,
            $"'{SubjectOf(diff.RelationSubjectTypeAdded.ChangedSubjectType)}' may now hold relation", diff.RelationSubjectTypeAdded.Relation),
        Diff.DiffOneofCase.RelationSubjectTypeRemoved => OfRelation(SchemaDifferenceKind.Other,
            $"'{SubjectOf(diff.RelationSubjectTypeRemoved.ChangedSubjectType)}' may no longer hold relation", diff.RelationSubjectTypeRemoved.Relation),

        Diff.DiffOneofCase.PermissionAdded => OfPermission(SchemaDifferenceKind.PermissionAdded, "new permission", diff.PermissionAdded),
        Diff.DiffOneofCase.PermissionRemoved => OfPermission(SchemaDifferenceKind.PermissionRemoved, "removed permission", diff.PermissionRemoved),
        Diff.DiffOneofCase.PermissionDocCommentChanged => OfPermission(SchemaDifferenceKind.CommentChanged, "changed comment on permission", diff.PermissionDocCommentChanged),
        Diff.DiffOneofCase.PermissionExprChanged => OfPermission(SchemaDifferenceKind.Other, "changed rule of permission", diff.PermissionExprChanged),

        Diff.DiffOneofCase.CaveatAdded => new(SchemaDifferenceKind.CaveatAdded, diff.CaveatAdded.Name, null, $"new caveat '{diff.CaveatAdded.Name}'"),
        Diff.DiffOneofCase.CaveatRemoved => Other(diff.CaveatRemoved.Name, null, $"removed caveat '{diff.CaveatRemoved.Name}'"),
        Diff.DiffOneofCase.CaveatDocCommentChanged => new(SchemaDifferenceKind.CommentChanged, diff.CaveatDocCommentChanged.Name, null,
            $"changed comment on caveat '{diff.CaveatDocCommentChanged.Name}'"),
        Diff.DiffOneofCase.CaveatExprChanged => Other(diff.CaveatExprChanged.Name, null, $"changed rule of caveat '{diff.CaveatExprChanged.Name}'"),
        Diff.DiffOneofCase.CaveatParameterAdded => OfParameter("new parameter", diff.CaveatParameterAdded),
        Diff.DiffOneofCase.CaveatParameterRemoved => OfParameter("removed parameter", diff.CaveatParameterRemoved),
        Diff.DiffOneofCase.CaveatParameterTypeChanged => OfParameter("changed type of parameter", diff.CaveatParameterTypeChanged.Parameter),

        // A newer engine may report kinds this client does not know. They still have to be seen and approved.
        _ => Other("", null, "a difference this version cannot describe; compare the two schemas by hand"),
    };

    private static SchemaDifference Other(string owner, string? member, string description) =>
        new(SchemaDifferenceKind.Other, owner, member, description);

    private static SchemaDifference OfRelation(SchemaDifferenceKind kind, string what, Az.ReflectionRelation relation) =>
        new(kind, relation.ParentDefinitionName, relation.Name, $"{what} '{relation.Name}' on '{relation.ParentDefinitionName}'");

    private static SchemaDifference OfPermission(SchemaDifferenceKind kind, string what, Az.ReflectionPermission permission) =>
        new(kind, permission.ParentDefinitionName, permission.Name, $"{what} '{permission.Name}' on '{permission.ParentDefinitionName}'");

    private static SchemaDifference OfParameter(string what, Az.ReflectionCaveatParameter parameter) =>
        Other(parameter.ParentCaveatName, null, $"{what} '{parameter.Name}' of caveat '{parameter.ParentCaveatName}'");

    /// <summary>The subject as the schema writes it. A trait the API does not report, such as an expiry, cannot be shown.</summary>
    private static string SubjectOf(Az.ReflectionTypeReference type)
    {
        var subject = ToAllowedSubject(type);
        var suffix = subject.IsWildcard ? ":*" : subject.Relation is { } relation ? "#" + relation : "";
        return subject.Type + suffix + (subject.Caveat is { } caveat ? $" with {caveat}" : "");
    }

    private static ReflectedDefinition ToDefinition(Az.ReflectionDefinition definition) => new(
        definition.Name,
        definition.Relations.Select(r => new ReflectedRelation(r.Name, r.SubjectTypes.Select(ToAllowedSubject).ToList())).ToList(),
        definition.Permissions.Select(p => p.Name).ToList());

    private static AllowedSubject ToAllowedSubject(Az.ReflectionTypeReference type) => new(
        type.SubjectDefinitionName,
        type.HasOptionalRelationName && type.OptionalRelationName.Length > 0 ? type.OptionalRelationName : null,
        type.HasIsPublicWildcard && type.IsPublicWildcard,
        type.OptionalCaveatName.Length > 0 ? type.OptionalCaveatName : null);
}
