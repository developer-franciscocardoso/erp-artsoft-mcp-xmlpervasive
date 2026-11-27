<?php

declare(strict_types=1);

// Local trusted adapter. Only the MCP's reviewed read path calls this worker.
// stdout is a bounded JSON-lines protocol; application output is discarded.
ini_set('display_errors', '0');
ob_start(static fn (string $output): string => '');
$root = realpath($argv[1] ?? '');
if ($root === false || !is_file($root.'/bootstrap/app.php')) {
    exit(2);
}
require $root.'/vendor/autoload.php';
$app = require $root.'/bootstrap/app.php';
$app->make(Illuminate\Contracts\Console\Kernel::class)->bootstrap();
$defaultKey = $argv[2] ?? '';
$sessions = [];
$initialSourceStamp = sourceStamp();

function sourceStamp(): string
{
    global $root;
    $paths = ['.env', 'bootstrap/app.php', 'bootstrap/cache/config.php',
        'app/Services/ARTSOFT/ArtsoftService.php',
        'app/Services/ARTSOFT/ArtsoftConnector.php',
        'app/Models/XmlServiceConfiguration.php'];
    $files = array_map(static fn ($path) => $root.'/'.$path, $paths);
    $files = array_merge($files, glob($root.'/config/*.php') ?: []);
    sort($files);
    $hashes = [];
    foreach ($files as $file) {
        $hashes[] = is_file($file) ? hash_file('sha256', $file) : 'missing';
    }
    // Only a fingerprint leaves the project, never config/secret contents.
    return hash('sha256', $root.json_encode($hashes));
}

function records(): array
{
    if (!config('template.xml_service_enabled')) {
        throw new RuntimeException('xmlservice_disabled');
    }
    return App\Models\XmlServiceConfiguration::query()->get()->all();
}

function revision(object $record): string
{
    global $initialSourceStamp;
    $keys = ['code', 'host', 'port', 'username', 'password', 'database',
        'year', 'enabled', 'options'];
    $values = [];
    foreach ($keys as $key) {
        $values[$key] = $record->getRawOriginal($key);
    }
    return hash('sha256', $initialSourceStamp
        .json_encode($values, JSON_THROW_ON_ERROR));
}

function inventory(string $defaultKey): array
{
    $connections = [];
    foreach (records() as $record) {
        $connections[] = [
            'code' => $record->code, 'name' => $record->name,
            'year' => (int) $record->year,
            'enabled' => (bool) $record->enabled,
            'revision' => revision($record),
        ];
    }
    $default = $defaultKey === '' ? null : config($defaultKey);
    if ($default !== null && !is_string($default)) {
        throw new RuntimeException('invalid_default');
    }
    return ['success' => true, 'inventory' => [
        'connections' => $connections, 'defaultCompany' => $default,
    ]];
}

function selected(array $request): object
{
    $found = array_values(array_filter(records(), static fn ($record) =>
        $record->code === ($request['company'] ?? null)
        && (int) $record->year === ($request['year'] ?? null)
        && $record->enabled));
    if (count($found) !== 1
        || revision($found[0]) !== ($request['revision'] ?? null)) {
        throw new RuntimeException('context_changed');
    }
    return $found[0];
}

function readRequest(array $request, array &$sessions): array
{
    $record = selected($request);
    $service = $request['service'] ?? '';
    if (!in_array($service,
        ['ArtDB/_DbTables', 'ArtDB/_TblDesc', 'Queries/Query'], true)) {
        throw new RuntimeException('unsupported_service');
    }
    $payload = $request['payload'] ?? null;
    if (!is_string($payload) || strlen($payload) > 1048576
        || stripos($payload, '<!DOCTYPE') !== false) {
        throw new RuntimeException('invalid_payload');
    }
    $timeout = $request['timeout'] ?? 15;
    if (!is_int($timeout) || $timeout < 1 || $timeout > 60) {
        throw new RuntimeException('invalid_timeout');
    }
    $key = $record->code.':'.revision($record).':'.$timeout;
    // Keep one pinned session; config changes discard the old connector.
    $instance = $sessions[$key] ?? new
        App\Services\ARTSOFT\ArtsoftService($record->code, $timeout);
    $sessions = [$key => $instance];
    $result = $instance->doRequest($service, $payload);
    selected($request);
    if (($result['company'] ?? null) !== $record->code) {
        throw new RuntimeException('context_changed');
    }
    if (!($result['success'] ?? false)) {
        return ['success' => false, 'error' => 'service_failure',
            'transient' => in_array($result['http_status'] ?? 0,
                [429, 502, 503, 504], true)
                || in_array($result['connection_error'] ?? 0,
                    [6, 7, 28], true)];
    }
    $data = $result['data'] ?? null;
    if (!is_string($data) || strlen($data) > 1048576) {
        throw new RuntimeException('response_limit');
    }
    return ['success' => true, 'company' => $record->code,
        'revision' => revision($record), 'data' => $data];
}

while (($line = fgets(STDIN, 2097153)) !== false) {
    try {
        clearstatcache();
        if (sourceStamp() !== $initialSourceStamp) {
            throw new RuntimeException('context_changed');
        }
        if (!str_ends_with($line, "\n")) {
            throw new RuntimeException('request_limit');
        }
        $request = json_decode($line, true, 64, JSON_THROW_ON_ERROR);
        $reply = match ($request['action'] ?? '') {
            'list' => inventory($defaultKey),
            'read' => readRequest($request, $sessions),
            default => throw new RuntimeException('unsupported_action'),
        };
    } catch (Throwable $error) {
        $safe = ['xmlservice_disabled', 'invalid_default', 'context_changed',
            'unsupported_service', 'invalid_payload', 'invalid_timeout',
            'response_limit', 'request_limit', 'unsupported_action'];
        $code = in_array($error->getMessage(), $safe, true)
            ? $error->getMessage() : 'bridge_failure';
        $reply = ['success' => false, 'error' => $code];
        $sessions = [];
    }
    fwrite(STDOUT, json_encode($reply,
        JSON_THROW_ON_ERROR | JSON_INVALID_UTF8_SUBSTITUTE)."\n");
    fflush(STDOUT);
    if (($reply['error'] ?? '') === 'request_limit') { break; }
}
