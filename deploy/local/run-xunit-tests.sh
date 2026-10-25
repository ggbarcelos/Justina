#!/bin/sh
set -eu

cd /src

test_status=0
run_suite() {
    if dotnet test --project "$1" \
        --configuration Release --no-build --no-restore --output Normal; then
        return 0
    else
        suite_status=$?
        if [ "$test_status" -eq 0 ]; then
            test_status=$suite_status
        fi
    fi
    return 0
}

run_suite tests/Justina.UnitTests/Justina.UnitTests.csproj
run_suite tests/Justina.Api.IntegrationTests/Justina.Api.IntegrationTests.csproj
run_suite tests/Justina.AdminCore.ReferenceHostTests/Justina.AdminCore.ReferenceHostTests.csproj

exit "$test_status"
