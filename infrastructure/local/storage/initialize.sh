#!/bin/sh
set -eu

for attempt in $(seq 1 60); do
    if mc alias set banking http://minio:9000 banking-root "$STORAGE_ROOT_PASSWORD" >/dev/null 2>&1 &&
        mc ready banking >/dev/null 2>&1; then
        break
    fi
    if [ "$attempt" = 60 ]; then
        echo 'Storage did not become ready.' >&2
        exit 1
    fi
    sleep 2
done

mc mb --ignore-existing banking/kyc-quarantine banking/kyc-private
mc version enable banking/kyc-quarantine
mc encrypt set sse-s3 banking/kyc-quarantine
mc encrypt set sse-s3 banking/kyc-private
mc ilm rule import banking/kyc-quarantine < /setup/quarantine-lifecycle.json
mc admin user add banking "$STORAGE_ACCESS_KEY" "$STORAGE_SECRET_KEY" >/dev/null
mc admin policy create banking banking-kyc /setup/runtime-policy.json
mc admin policy attach banking banking-kyc --user "$STORAGE_ACCESS_KEY" >/dev/null
