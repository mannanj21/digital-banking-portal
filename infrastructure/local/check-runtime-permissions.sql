DO $$
BEGIN
    IF current_user <> 'banking_runtime'
        OR pg_has_role(current_user, 'banking_migrator', 'MEMBER')
        OR has_database_privilege(current_database(), 'CREATE,TEMPORARY')
        OR has_schema_privilege('public', 'CREATE') THEN
        RAISE EXCEPTION 'The application role has unexpected privileges';
    END IF;

    IF NOT has_table_privilege('public."__EFMigrationsHistory"', 'SELECT')
        OR has_table_privilege('public."__EFMigrationsHistory"', 'INSERT,UPDATE,DELETE,TRUNCATE')
        OR NOT has_sequence_privilege('public.application_reference_number', 'USAGE')
        OR NOT has_sequence_privilege('public.ticket_reference_number', 'USAGE') THEN
        RAISE EXCEPTION 'The application role does not have the expected migration and sequence grants';
    END IF;

    IF NOT EXISTS (SELECT 1 FROM public."__EFMigrationsHistory") THEN
        RAISE EXCEPTION 'No migrations have been applied';
    END IF;

    IF NOT has_table_privilege('public.audit_logs', 'SELECT')
        OR NOT has_table_privilege('public.audit_logs', 'INSERT')
        OR has_table_privilege('public.audit_logs', 'UPDATE,DELETE,TRUNCATE') THEN
        RAISE EXCEPTION 'Audit rows must be append-only for the runtime role';
    END IF;

    IF NOT has_table_privilege('public.products', 'SELECT')
        OR NOT has_table_privilege('public.product_required_documents', 'SELECT')
        OR has_table_privilege('public.products', 'INSERT,UPDATE,DELETE,TRUNCATE')
        OR has_table_privilege('public.product_required_documents', 'INSERT,UPDATE,DELETE,TRUNCATE')
        OR NOT has_table_privilege('public.customer_profiles', 'SELECT')
        OR NOT has_table_privilege('public.customer_profiles', 'INSERT')
        OR NOT has_table_privilege('public.customer_profiles', 'UPDATE')
        OR has_table_privilege('public.customer_profiles', 'DELETE,TRUNCATE') THEN
        RAISE EXCEPTION 'Catalogue and profile runtime privileges do not match their API access';
    END IF;

    IF NOT has_table_privilege('public.applications', 'SELECT')
        OR NOT has_table_privilege('public.applications', 'INSERT')
        OR NOT has_table_privilege('public.applications', 'UPDATE')
        OR has_table_privilege('public.applications', 'DELETE,TRUNCATE')
        OR has_table_privilege('public.documents', 'DELETE,TRUNCATE')
        OR has_table_privilege('public.application_status_history', 'UPDATE,DELETE,TRUNCATE')
        OR has_table_privilege('public.application_profile_snapshots', 'UPDATE,DELETE,TRUNCATE') THEN
        RAISE EXCEPTION 'Application history, snapshots and documents must preserve history';
    END IF;

    IF NOT has_table_privilege('public.application_info_requests', 'SELECT')
        OR NOT has_table_privilege('public.application_info_requests', 'INSERT')
        OR NOT has_table_privilege('public.application_info_requests', 'UPDATE')
        OR has_table_privilege('public.application_info_requests', 'DELETE,TRUNCATE') THEN
        RAISE EXCEPTION 'Information requests must preserve history';
    END IF;

    IF NOT has_function_privilege('public.clean_processed_outbox()', 'EXECUTE')
        OR has_table_privilege('public.outbox_events', 'DELETE,TRUNCATE')
        OR NOT has_column_privilege('public.notifications', 'IsRead', 'UPDATE')
        OR has_column_privilege('public.notifications', 'Body', 'UPDATE') THEN
        RAISE EXCEPTION 'Notification or outbox cleanup grants are incorrect';
    END IF;

    IF NOT has_table_privilege('public.tickets', 'UPDATE')
        OR NOT has_table_privilege('public.ticket_sla_cycles', 'UPDATE')
        OR NOT has_table_privilege('public.ticket_messages', 'INSERT')
        OR has_table_privilege('public.tickets', 'DELETE,TRUNCATE')
        OR has_table_privilege('public.ticket_messages', 'UPDATE,DELETE,TRUNCATE')
        OR has_table_privilege('public.ticket_status_history', 'UPDATE,DELETE,TRUNCATE') THEN
        RAISE EXCEPTION 'Ticket state and append-only ticket records have incorrect grants';
    END IF;

    IF NOT has_table_privilege('public.playbook_templates', 'SELECT')
        OR has_table_privilege('public.playbook_templates', 'INSERT,UPDATE,DELETE')
        OR has_table_privilege('public.playbook_policies', 'INSERT,UPDATE,DELETE')
        OR NOT has_table_privilege('public.ai_analyses', 'UPDATE')
        OR NOT has_table_privilege('public.ai_feedback', 'INSERT')
        OR has_table_privilege('public.ai_feedback', 'UPDATE,DELETE,TRUNCATE') THEN
        RAISE EXCEPTION 'Assistant playbook, analysis or feedback grants are incorrect';
    END IF;

    IF NOT has_table_privilege('public.openrouter_attempts', 'INSERT')
        OR NOT has_column_privilege('public.openrouter_attempts', 'BlockedUntil', 'UPDATE')
        OR has_column_privilege('public.openrouter_attempts', 'CreatedAt', 'UPDATE')
        OR has_table_privilege('public.openrouter_attempts', 'DELETE,TRUNCATE') THEN
        RAISE EXCEPTION 'OpenRouter quota reservations must preserve their original timestamps';
    END IF;
END $$;
