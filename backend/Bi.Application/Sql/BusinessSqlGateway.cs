using System.Data.Common;
using Bi.Application.Services;
using Bi.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace Bi.Application.Sql;

/// <summary>
/// 业务库SQL统一网关实现
/// </summary>
public class BusinessSqlGateway : IBusinessSqlGateway
{
    /// <summary>超过该耗时的查询写入慢查询日志表</summary>
    private const long SlowLogMinElapsedMs = 3000;

    private const int DefaultTimeoutSeconds = 30;
    private const int MaxTimeoutSeconds = 300;

    private readonly IConfigService _configService;
    private readonly ISlowQueryService _slowQueryService;
    private readonly ILogger<BusinessSqlGateway> _logger;

    public BusinessSqlGateway(
        IConfigService configService,
        ISlowQueryService slowQueryService,
        ILogger<BusinessSqlGateway> logger)
    {
        _configService = configService;
        _slowQueryService = slowQueryService;
        _logger = logger;
    }

    /// <inheritdoc />
    public void EnsureSafe(string sql) => SqlSafetyValidator.EnsureSafe(sql);

    /// <inheritdoc />
    public async Task<BusinessQueryResult> ExecuteAsync(BusinessQueryRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        SqlSafetyValidator.EnsureSafe(request.Sql);

        var executedSql = request.Sql;
        if (request.MaxRows.HasValue)
        {
            executedSql = BusinessSqlLimiter.Apply(request.Sql, request.DatasourceType, request.MaxRows.Value, request.RowLimitMode);
        }

        var timeout = await ResolveTimeoutSecondsAsync(request.TimeoutSeconds);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = new BusinessQueryResult { ExecutedSql = executedSql };

        using (var conn = BusinessDbConnectionFactory.Create(request.DatasourceType, request.ConnString))
        {
            await conn.OpenAsync(ct);

            using var cmd = conn.CreateCommand();
            cmd.CommandText = executedSql;
            cmd.CommandTimeout = timeout;
            AddParameters(cmd, request.Parameters);

            using var reader = await cmd.ExecuteReaderAsync(ct);

            for (int i = 0; i < reader.FieldCount; i++)
            {
                result.Columns.Add(reader.GetName(i));
                result.ColumnTypes.Add(reader.GetDataTypeName(i));
            }

            var effectiveMax = BusinessSqlLimiter.ClampMaxRows(request.MaxRows ?? BusinessQueryRequest.HardMaxRows);
            while (await reader.ReadAsync(ct))
            {
                if (result.Rows.Count >= effectiveMax)
                {
                    result.Truncated = true;
                    break;
                }

                var row = new Dictionary<string, object?>(reader.FieldCount);
                for (int i = 0; i < reader.FieldCount; i++)
                    row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                result.Rows.Add(row);
            }
        }

        sw.Stop();
        result.ElapsedMs = sw.ElapsedMilliseconds;
        await WriteAuditAsync(request, executedSql, result);
        return result;
    }

    /// <inheritdoc />
    public async Task<object?> ExecuteScalarAsync(BusinessQueryRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        SqlSafetyValidator.EnsureSafe(request.Sql);

        var timeout = await ResolveTimeoutSecondsAsync(request.TimeoutSeconds);
        var sw = System.Diagnostics.Stopwatch.StartNew();

        using var conn = BusinessDbConnectionFactory.Create(request.DatasourceType, request.ConnString);
        await conn.OpenAsync(ct);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = request.Sql;
        cmd.CommandTimeout = timeout;
        AddParameters(cmd, request.Parameters);

        var value = await cmd.ExecuteScalarAsync(ct);
        sw.Stop();

        _logger.LogInformation(
            "业务SQL执行(标量): purpose={Purpose}, datasourceId={DatasourceId}, userId={UserId}, 耗时={Elapsed}ms, sql={SqlHead}",
            request.Purpose, request.DatasourceId, request.UserId, sw.ElapsedMilliseconds, Head(request.Sql));

        if (sw.ElapsedMilliseconds >= SlowLogMinElapsedMs)
            await TryLogSlowQueryAsync(request, request.Sql, sw.ElapsedMilliseconds);

        return value;
    }

    private static void AddParameters(DbCommand cmd, List<BusinessSqlParam>? parameters)
    {
        if (parameters == null || parameters.Count == 0) return;

        foreach (var p in parameters)
        {
            var dp = cmd.CreateParameter();
            var name = p.Name?.TrimStart('@', '?', '$') ?? string.Empty;
            dp.ParameterName = "@" + name;
            dp.Value = p.Value ?? System.DBNull.Value;
            cmd.Parameters.Add(dp);
        }
    }

    private async Task<int> ResolveTimeoutSecondsAsync(int? requestTimeout)
    {
        if (requestTimeout.HasValue)
            return Math.Clamp(requestTimeout.Value, 1, MaxTimeoutSeconds);

        try
        {
            var configured = await _configService.GetAsync<int>(ConfigKeys.QueryTimeoutSeconds, DefaultTimeoutSeconds);
            return Math.Clamp(configured <= 0 ? DefaultTimeoutSeconds : configured, 1, MaxTimeoutSeconds);
        }
        catch
        {
            return DefaultTimeoutSeconds;
        }
    }

    private async Task WriteAuditAsync(BusinessQueryRequest request, string executedSql, BusinessQueryResult result)
    {
        _logger.LogInformation(
            "业务SQL执行: purpose={Purpose}, datasourceId={DatasourceId}, userId={UserId}, rows={Rows}（截断={Truncated}）, 耗时={Elapsed}ms, sql={SqlHead}",
            request.Purpose, request.DatasourceId, request.UserId, result.RowCount, result.Truncated,
            result.ElapsedMs, Head(executedSql));

        if (result.ElapsedMs >= SlowLogMinElapsedMs)
            await TryLogSlowQueryAsync(request, executedSql, result.ElapsedMs);
    }

    /// <summary>慢查询留痕失败不影响主查询</summary>
    private async Task TryLogSlowQueryAsync(BusinessQueryRequest request, string sql, long elapsedMs)
    {
        try
        {
            if (elapsedMs < _slowQueryService.GetThresholdMs()) return;
            await _slowQueryService.LogSlowQueryAsync(request.DatasourceId, request.ChartId, sql, elapsedMs, request.UserId?.ToString());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "慢查询记录写入失败: datasourceId={DatasourceId}", request.DatasourceId);
        }
    }

    private static string Head(string sql)
        => sql.Length > 200 ? sql[..200] + "..." : sql;
}
