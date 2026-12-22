using Microsoft.Data.Sqlite;

namespace TraceFold.Media.Infrastructure.Backup;

/// <summary>
/// Raw-database guard for restore and relocation paths that do not construct an
/// EF model over the staged database. Any nonterminal launch or malformed
/// terminal evidence is unresolved executable state and blocks completion.
/// </summary>
internal static class SoftwareLaunchLedgerDatabasePolicy
{
    internal const string RelocationNonterminalCode =
        "relocation.database_nonterminal_software_launch";

    internal static async Task<bool> HasUnresolvedStateAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command =
            connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1
            WHERE EXISTS (
                SELECT 1
                FROM software_launch_operations AS operation
                WHERE operation.state IS NULL
                    OR lower(operation.state) NOT IN
                        ('starting', 'createdsuspended', 'running', 'unknown',
                         'exited', 'notstarted')
                    OR lower(operation.state) IN
                        ('starting', 'createdsuspended', 'running', 'unknown')
                    OR operation.revision < 0
                    OR (lower(operation.state) = 'starting'
                        AND operation.revision <> 0)
                    OR (lower(operation.state) IN
                            ('createdsuspended', 'running', 'unknown',
                             'exited', 'notstarted')
                        AND operation.revision < 1)
                    OR (lower(operation.state) = 'createdsuspended'
                        AND (operation.revision <> 1
                            OR operation.reason_code IS NOT NULL
                            OR operation.process_id IS NULL
                            OR operation.process_id <= 0
                            OR operation.process_creation_time_utc_file_time
                                IS NULL
                            OR operation.process_creation_time_utc_file_time
                                <= 0
                            OR operation.job_reference IS NULL
                            OR operation.job_reference = ''))
                    OR (lower(operation.state) = 'exited'
                        AND (operation.tree_exit_evidence_id IS NULL
                            OR operation.tree_exit_evidence_launch_id
                                <> operation.launch_id
                            OR operation.tree_exit_evidence_config_fingerprint
                                <> operation.config_fingerprint
                            OR operation.no_process_evidence_id IS NOT NULL
                            OR operation.no_process_evidence_launch_id
                                IS NOT NULL
                            OR operation.no_process_evidence_config_fingerprint
                                IS NOT NULL
                            OR operation.no_process_reason IS NOT NULL))
                    OR (lower(operation.state) = 'notstarted'
                        AND (operation.no_process_evidence_id IS NULL
                            OR operation.no_process_evidence_launch_id
                                <> operation.launch_id
                            OR operation.no_process_evidence_config_fingerprint
                                <> operation.config_fingerprint
                            OR operation.no_process_reason IS NULL
                            OR operation.tree_exit_evidence_id IS NOT NULL
                            OR operation.tree_exit_evidence_launch_id
                                IS NOT NULL
                            OR operation.tree_exit_evidence_config_fingerprint
                                IS NOT NULL))
                    OR (lower(operation.state) NOT IN
                            ('exited', 'notstarted')
                        AND (operation.tree_exit_evidence_id IS NOT NULL
                            OR operation.tree_exit_evidence_launch_id
                                IS NOT NULL
                            OR operation.tree_exit_evidence_config_fingerprint
                                IS NOT NULL
                            OR operation.no_process_evidence_id IS NOT NULL
                            OR operation.no_process_evidence_launch_id
                                IS NOT NULL
                            OR operation.no_process_evidence_config_fingerprint
                                IS NOT NULL))
                    OR (lower(operation.state) IN
                            ('starting', 'createdsuspended', 'running', 'unknown')
                        AND operation.no_process_reason IS NOT NULL)
                    OR ((operation.tree_exit_evidence_id IS NULL)
                        <> (operation.tree_exit_evidence_launch_id IS NULL))
                    OR ((operation.tree_exit_evidence_id IS NULL)
                        <> (operation.tree_exit_evidence_config_fingerprint
                                IS NULL))
                    OR ((operation.no_process_evidence_id IS NULL)
                        <> (operation.no_process_evidence_launch_id IS NULL))
                    OR ((operation.no_process_evidence_id IS NULL)
                        <> (operation.no_process_evidence_config_fingerprint
                                IS NULL))
            )
            OR EXISTS (
                SELECT 1
                FROM software_launch_transitions AS transition
                LEFT JOIN software_launch_operations AS operation
                    ON operation.launch_id = transition.launch_id
                WHERE operation.launch_id IS NULL
                    OR transition.config_fingerprint
                        <> operation.config_fingerprint
                    OR transition.previous_state IS NULL
                    OR lower(transition.previous_state) NOT IN
                        ('starting', 'createdsuspended', 'running', 'unknown',
                         'exited', 'notstarted')
                    OR transition.target_state IS NULL
                    OR lower(transition.target_state) NOT IN
                        ('starting', 'createdsuspended', 'running', 'unknown',
                         'exited', 'notstarted')
                    OR transition.result_revision
                        <> transition.expected_revision + 1
                    OR (lower(transition.target_state) = 'createdsuspended'
                        AND (lower(transition.previous_state) <> 'starting'
                            OR transition.expected_revision <> 0
                            OR transition.reason_code IS NOT NULL
                            OR transition.process_id IS NULL
                            OR transition.process_id <= 0
                            OR transition.process_creation_time_utc_file_time
                                IS NULL
                            OR transition.process_creation_time_utc_file_time
                                <= 0
                            OR transition.job_reference IS NULL
                            OR transition.job_reference = ''))
                    OR (lower(transition.previous_state) = 'createdsuspended'
                        AND (transition.expected_revision <> 1
                            OR lower(transition.target_state) NOT IN
                                ('running', 'unknown', 'exited')))
                    OR (lower(transition.target_state) = 'running'
                        AND lower(transition.previous_state)
                            <> 'createdsuspended')
                    OR (lower(transition.target_state) = 'exited'
                        AND (transition.tree_exit_evidence_id IS NULL
                            OR transition.tree_exit_evidence_launch_id
                                <> transition.launch_id
                            OR transition.tree_exit_evidence_config_fingerprint
                                <> transition.config_fingerprint
                            OR transition.no_process_reason IS NOT NULL))
                    OR (lower(transition.target_state) = 'notstarted'
                        AND (transition.no_process_evidence_id IS NULL
                            OR transition.no_process_evidence_launch_id
                                <> transition.launch_id
                            OR transition.no_process_evidence_config_fingerprint
                                <> transition.config_fingerprint
                            OR transition.no_process_reason IS NULL))
                    OR (lower(transition.target_state) NOT IN
                            ('exited', 'notstarted')
                        AND (transition.tree_exit_evidence_id IS NOT NULL
                            OR transition.tree_exit_evidence_launch_id
                                IS NOT NULL
                            OR transition.tree_exit_evidence_config_fingerprint
                                IS NOT NULL
                            OR transition.no_process_evidence_id IS NOT NULL
                            OR transition.no_process_evidence_launch_id
                                IS NOT NULL
                            OR transition.no_process_evidence_config_fingerprint
                                IS NOT NULL))
                    OR (lower(transition.target_state) IN
                            ('starting', 'createdsuspended', 'running', 'unknown')
                        AND transition.no_process_reason IS NOT NULL)
                    OR ((transition.tree_exit_evidence_id IS NULL)
                        <> (transition.tree_exit_evidence_launch_id IS NULL))
                    OR ((transition.tree_exit_evidence_id IS NULL)
                        <> (transition.tree_exit_evidence_config_fingerprint
                                IS NULL))
                    OR ((transition.no_process_evidence_id IS NULL)
                        <> (transition.no_process_evidence_launch_id IS NULL))
                    OR ((transition.no_process_evidence_id IS NULL)
                        <> (transition.no_process_evidence_config_fingerprint
                                IS NULL))
            )
            LIMIT 1
            """;
        object? value =
            await command.ExecuteScalarAsync(cancellationToken);
        return value is not null;
    }
}
