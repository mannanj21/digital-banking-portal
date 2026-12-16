\getenv migrator_password BANKING_MIGRATOR_PASSWORD
\getenv runtime_password BANKING_RUNTIME_PASSWORD

CREATE ROLE banking_migrator LOGIN PASSWORD :'migrator_password';
CREATE ROLE banking_runtime LOGIN PASSWORD :'runtime_password';

ALTER DATABASE banking_portal OWNER TO banking_migrator;
REVOKE CONNECT, TEMPORARY ON DATABASE banking_portal FROM PUBLIC;
GRANT CONNECT ON DATABASE banking_portal TO banking_runtime;

REVOKE ALL ON SCHEMA public FROM PUBLIC;
GRANT USAGE ON SCHEMA public TO banking_runtime;
