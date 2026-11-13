from __future__ import annotations

import asyncio
import importlib
import os

import pytest

from ftp.common import DualLaneUploadQueue

main_module = importlib.import_module("main")
stream_service_module = importlib.import_module("stream_service")


@pytest.mark.asyncio
async def test_stream_service_cancels_http_server_when_supervisor_lease_is_lost(monkeypatch):
    started = asyncio.Event()
    cancelled = asyncio.Event()

    async def missing_owner(stop_event, port, token, interval=5):
        assert port == 12345
        assert token == "lease-token"
        await started.wait()
        stop_event.set()

    class Server:
        async def serve_forever(self):
            started.set()
            try:
                await asyncio.Future()
            except asyncio.CancelledError:
                cancelled.set()
                raise

    monkeypatch.setattr(main_module, "_watch_server_owner", missing_owner)
    monkeypatch.setenv("NEBULA_CACHE_LEASE_PORT", "12345")
    monkeypatch.setenv("NEBULA_CACHE_LEASE_TOKEN", "lease-token")

    await stream_service_module._serve_until_owner_stops(Server())

    assert cancelled.is_set()


@pytest.mark.asyncio
async def test_stream_service_cancels_watchdog_when_http_server_stops(monkeypatch):
    watchdog_cancelled = asyncio.Event()

    async def live_owner(stop_event, _port, _token, interval=5):
        try:
            await asyncio.Future()
        except asyncio.CancelledError:
            watchdog_cancelled.set()
            raise

    class Server:
        async def serve_forever(self):
            return

    monkeypatch.setattr(main_module, "_watch_server_owner", live_owner)
    monkeypatch.setenv("NEBULA_CACHE_LEASE_PORT", "12345")
    monkeypatch.setenv("NEBULA_CACHE_LEASE_TOKEN", "lease-token")

    await stream_service_module._serve_until_owner_stops(Server())

    assert watchdog_cancelled.is_set()


@pytest.mark.asyncio
async def test_stream_service_keeps_legacy_behavior_without_supervisor_lease(monkeypatch):
    called = asyncio.Event()

    class Server:
        async def serve_forever(self):
            called.set()

    monkeypatch.delenv("NEBULA_CACHE_LEASE_PORT", raising=False)
    monkeypatch.delenv("NEBULA_CACHE_LEASE_TOKEN", raising=False)

    await stream_service_module._serve_until_owner_stops(Server())

    assert called.is_set()


@pytest.mark.asyncio
async def test_supervisor_lease_requires_authenticated_live_owner():
    received = []

    async def handle(reader, writer):
        import json

        received.append(json.loads(await reader.readline()))
        writer.write(b'{"ok":true}\n')
        await writer.drain()
        writer.close()
        await writer.wait_closed()

    server = await asyncio.start_server(handle, "127.0.0.1", 0)
    try:
        port = server.sockets[0].getsockname()[1]
        assert await main_module._supervisor_lease_is_alive(port, "test-secret")
        assert received == [{"action": "heartbeat", "token": "test-secret"}]
    finally:
        server.close()
        await server.wait_closed()


@pytest.mark.asyncio
async def test_orphan_watchdog_stops_worker_after_three_failed_heartbeats(monkeypatch):
    calls = 0

    async def owner_missing(_port, _token):
        nonlocal calls
        calls += 1
        return False

    monkeypatch.setattr(main_module, "_supervisor_lease_is_alive", owner_missing)
    stop_event = asyncio.Event()

    await main_module._watch_server_owner(stop_event, 12345, "test-secret", interval=0)

    assert stop_event.is_set()
    assert calls == 3


@pytest.mark.asyncio
async def test_orphan_watchdog_keeps_worker_when_owner_heartbeat_recovers(monkeypatch):
    calls = 0

    async def owner_health(_port, _token):
        nonlocal calls
        calls += 1
        return calls > 1

    monkeypatch.setattr(main_module, "_supervisor_lease_is_alive", owner_health)
    stop_event = asyncio.Event()
    watchdog = asyncio.create_task(
        main_module._watch_server_owner(stop_event, 12345, "test-secret", interval=0)
    )
    try:
        await asyncio.sleep(0.01)
    finally:
        watchdog.cancel()
        with pytest.raises(asyncio.CancelledError):
            await watchdog

    assert calls > 1
    assert not stop_event.is_set()


@pytest.mark.asyncio
async def test_channel_access_checks_run_concurrently_for_all_upload_bots():
    active = 0
    peak_active = 0

    class Bot:
        async def get_chat(self, _target):
            nonlocal active, peak_active
            active += 1
            peak_active = max(peak_active, active)
            await asyncio.sleep(0.01)
            active -= 1

    bots = [Bot() for _ in range(27)]
    failed = await main_module._confirm_upload_bots(bots, "channel", first_index=2)

    assert failed == []
    assert peak_active == 8


@pytest.mark.asyncio
async def test_main_rejects_missing_configuration_before_starting_resources(monkeypatch, tmp_path):
    started = []

    def missing_config():
        raise RuntimeError("MONGODB is required")

    monkeypatch.setattr(main_module, "get_required_config", missing_config)
    monkeypatch.setattr(main_module, "Client", lambda *_args, **_kwargs: started.append("bot"))
    monkeypatch.setenv("SESSIONS_DIR", str(tmp_path / "sessions"))

    assert await main_module.main() == 1
    assert started == []
    assert not (tmp_path / "sessions").exists()


@pytest.mark.asyncio
async def test_main_stops_started_bots_when_mongo_indexes_fail(monkeypatch, tmp_path):
    events = []

    class Bot:
        async def start(self):
            events.append("bot-start")

        async def stop(self):
            events.append("bot-stop")

    class AsyncClient:
        def __init__(self, *_args, **_kwargs):
            pass

        def __getitem__(self, _name):
            return object()

        async def close(self):
            events.append("mongo-close")
            raise RuntimeError("mongo close failed")

    async def broken_indexes(_database):
        raise RuntimeError("mongo index unavailable")

    monkeypatch.setattr(main_module, "get_required_config", lambda: (123, "hash", ["token"]))
    monkeypatch.setattr(main_module, "Client", lambda *_args, **_kwargs: Bot())
    monkeypatch.setattr(main_module, "AsyncMongoClient", AsyncClient)
    monkeypatch.setattr(main_module, "resolve_channel", lambda _bot: asyncio.sleep(0, result="channel"))
    monkeypatch.setattr(main_module, "setup_database_indexes", broken_indexes)
    monkeypatch.setenv("SESSIONS_DIR", str(tmp_path / "sessions"))
    monkeypatch.setenv("MONGODB", "mongodb://fake")
    monkeypatch.setenv("MONGO_DATABASE", "nebula-test")

    assert await main_module.main() == 1
    assert events == ["bot-start", "mongo-close", "bot-stop"]


@pytest.mark.asyncio
async def test_main_closes_mongo_and_stops_bots_when_index_setup_is_cancelled(monkeypatch, tmp_path):
    events = []

    class Bot:
        async def start(self):
            events.append("bot-start")

        async def stop(self):
            events.append("bot-stop")

    class AsyncClient:
        def __init__(self, *_args, **_kwargs):
            pass

        def __getitem__(self, _name):
            return object()

        async def close(self):
            events.append("mongo-close")

    async def cancel_indexes(_database):
        raise asyncio.CancelledError

    monkeypatch.setattr(main_module, "get_required_config", lambda: (123, "hash", ["token"]))
    monkeypatch.setattr(main_module, "Client", lambda *_args, **_kwargs: Bot())
    monkeypatch.setattr(main_module, "AsyncMongoClient", AsyncClient)
    monkeypatch.setattr(main_module, "resolve_channel", lambda _bot: asyncio.sleep(0, result="channel"))
    monkeypatch.setattr(main_module, "setup_database_indexes", cancel_indexes)
    monkeypatch.setenv("SESSIONS_DIR", str(tmp_path / "sessions"))
    monkeypatch.setenv("MONGODB", "mongodb://fake")
    monkeypatch.setenv("MONGO_DATABASE", "nebula-test")

    with pytest.raises(asyncio.CancelledError):
        await main_module.main()

    assert events == ["bot-start", "mongo-close", "bot-stop"]


@pytest.mark.asyncio
async def test_main_stops_started_bots_when_ftp_security_configuration_is_invalid(monkeypatch, tmp_path):
    events = []

    class Bot:
        async def start(self):
            events.append("bot-start")

        async def stop(self):
            events.append("bot-stop")

    class AsyncClient:
        def __init__(self, *_args, **_kwargs):
            pass

        def __getitem__(self, _name):
            return object()

        async def close(self):
            events.append("mongo-close")

    async def setup_indexes(_database):
        return None

    def invalid_security(*_args):
        raise ValueError("invalid FTP TLS configuration")

    monkeypatch.setattr(main_module, "get_required_config", lambda: (123, "hash", ["token"]))
    monkeypatch.setattr(main_module, "Client", lambda *_args, **_kwargs: Bot())
    monkeypatch.setattr(main_module, "AsyncMongoClient", AsyncClient)
    monkeypatch.setattr(main_module, "resolve_channel", lambda _bot: asyncio.sleep(0, result="channel"))
    monkeypatch.setattr(main_module, "setup_database_indexes", setup_indexes)
    monkeypatch.setattr(main_module, "validate_ftp_security", invalid_security)
    monkeypatch.setenv("SESSIONS_DIR", str(tmp_path / "sessions"))
    monkeypatch.setenv("MONGODB", "mongodb://fake")
    monkeypatch.setenv("MONGO_DATABASE", "nebula-test")

    assert await main_module.main() == 1
    assert events == ["bot-start", "mongo-close", "bot-stop"]


@pytest.mark.asyncio
async def test_main_refuses_plaintext_when_tls_context_cannot_be_loaded(monkeypatch, tmp_path):
    events = []

    class Bot:
        async def start(self):
            events.append("bot-start")

        async def stop(self):
            events.append("bot-stop")

    class MotorClient:
        def __init__(self, *_args, **_kwargs):
            pass

        def __getitem__(self, _name):
            return object()

        async def close(self):
            events.append("mongo-close")

    class FTPServer:
        def __init__(self, *_args, **_kwargs):
            pass

        def _build_ssl_context(self, *_args):
            raise FileNotFoundError("certificate not found")

        def set_ssl_context(self, _context):
            raise AssertionError("invalid TLS context must not be installed")

        async def start(self, *_args):
            events.append("ftp-start")

    monkeypatch.setattr(main_module, "get_required_config", lambda: (123, "hash", ["token"]))
    monkeypatch.setattr(main_module, "Client", lambda *_args, **_kwargs: Bot())
    monkeypatch.setattr(main_module, "AsyncMongoClient", MotorClient)
    monkeypatch.setattr(main_module, "Server", FTPServer)
    monkeypatch.setattr(main_module, "MongoDBUserManager", lambda _mongo: object())
    monkeypatch.setattr(main_module, "resolve_channel", lambda _bot: asyncio.sleep(0, result="channel"))
    monkeypatch.setattr(main_module, "setup_database_indexes", lambda *_args: asyncio.sleep(0))
    monkeypatch.setattr(main_module, "validate_ftp_security", lambda *_args: True)
    monkeypatch.setattr(main_module, "FTP_SECURITY_MODE", "explicit")
    monkeypatch.setattr(main_module, "TLS_CERTFILE", "missing-cert.pem")
    monkeypatch.setattr(main_module, "TLS_KEYFILE", "missing-key.pem")
    monkeypatch.setattr(main_module, "TLS_REQUIRED", True)
    monkeypatch.setattr(main_module, "TLS_REQUIRE_CLIENT_CERT", False)
    monkeypatch.setattr(main_module, "PASSIVE_PORTS", None)
    monkeypatch.setenv("SESSIONS_DIR", str(tmp_path / "sessions"))
    monkeypatch.setenv("MONGODB", "mongodb://fake")
    monkeypatch.setenv("MONGO_DATABASE", "nebula-test")

    assert await main_module.main() == 1
    assert events == ["bot-start", "mongo-close", "bot-stop"]


@pytest.mark.parametrize(
    ("stream_only", "upload_in_flight"),
    [(True, False), (False, False), (False, True)],
    ids=["stream-only", "full-upload", "full-upload-in-flight"],
)
@pytest.mark.asyncio
async def test_main_closes_ftp_and_stops_before_upload_when_http_stream_bind_fails(monkeypatch, tmp_path):
    events = []

    class Bot:
        async def start(self):
            events.append("bot-start")

        async def stop(self):
            events.append("bot-stop")

    class MotorClient:
        def __init__(self, *_args, **_kwargs):
            pass

        def __getitem__(self, _name):
            return object()

        async def close(self):
            events.append("mongo-close")

    class FTPServer:
        connections = set()

        def __init__(self, *_args, **_kwargs):
            pass

        async def start(self, *_args):
            events.append("ftp-start")

        async def close(self):
            events.append("ftp-close")

    async def fail_http_stream(*_args, **_kwargs):
        raise OSError("port already in use")

    async def forbidden(*_args, **_kwargs):
        raise AssertionError("upload pipeline must not start")

    monkeypatch.setattr(main_module, "get_required_config", lambda: (123, "hash", ["token"]))
    monkeypatch.setattr(main_module, "Client", lambda *_args, **_kwargs: Bot())
    monkeypatch.setattr(main_module, "AsyncMongoClient", MotorClient)
    monkeypatch.setattr(main_module, "Server", FTPServer)
    monkeypatch.setattr(main_module, "MongoDBUserManager", lambda _mongo: object())
    monkeypatch.setattr(main_module, "resolve_channel", lambda _bot: asyncio.sleep(0, result="channel"))
    monkeypatch.setattr(main_module, "setup_database_indexes", lambda *_args: asyncio.sleep(0))
    monkeypatch.setattr(main_module, "validate_ftp_security", lambda *_args: False)
    monkeypatch.setattr(main_module, "start_http_stream_server", fail_http_stream)
    monkeypatch.setattr(main_module, "cleanup_strm_duplicate_records", forbidden)
    monkeypatch.setattr(main_module, "restore_pending_uploads", forbidden)
    monkeypatch.setattr(main_module, "queued_mongo_scanner", forbidden)
    monkeypatch.setattr(main_module, "upload_worker_parallel", forbidden)
    monkeypatch.setattr(main_module, "upload_small_file_worker", forbidden)
    monkeypatch.setattr(main_module, "STREAM_ONLY", False)
    monkeypatch.setattr(main_module, "CONTROL_ENABLED", False)
    monkeypatch.setattr(main_module, "FTP_SECURITY_MODE", "disabled")
    monkeypatch.setattr(main_module, "TLS_CERTFILE", "")
    monkeypatch.setattr(main_module, "TLS_KEYFILE", "")
    monkeypatch.setattr(main_module, "TLS_REQUIRED", False)
    monkeypatch.setattr(main_module, "TLS_REQUIRE_CLIENT_CERT", False)
    monkeypatch.setattr(main_module, "PASSIVE_PORTS", None)
    monkeypatch.setattr(main_module, "UPLOAD_QUEUE", asyncio.Queue())
    monkeypatch.setenv("SESSIONS_DIR", str(tmp_path / "sessions"))
    monkeypatch.setenv("MONGODB", "mongodb://fake")
    monkeypatch.setenv("MONGO_DATABASE", "nebula-test")
    monkeypatch.setenv("HOST", "127.0.0.1")
    monkeypatch.setenv("PORT", "21210")

    assert await main_module.main() == 1
    assert events == ["bot-start", "ftp-start", "ftp-close", "mongo-close", "bot-stop"]


@pytest.mark.asyncio
async def test_main_preserves_upload_queue_when_all_telegram_bots_fail(monkeypatch, tmp_path):
    events = []

    class Bot:
        async def start(self):
            raise RuntimeError("telegram unavailable")

    class MotorClient:
        def __init__(self, *_args, **_kwargs):
            pass

        def __getitem__(self, _name):
            return object()

    class FTPServer:
        connections = set()

        def __init__(self, *_args, **_kwargs):
            pass

        async def start(self, *_args):
            events.append("ftp-start")

        async def serve_forever(self):
            return

        async def close(self):
            events.append("ftp-close")

    async def background(*_args, **_kwargs):
        return None

    async def forbidden(*_args, **_kwargs):
        events.append("upload-pipeline-started")

    monkeypatch.setattr(main_module, "get_required_config", lambda: (123, "hash", ["token"]))
    monkeypatch.setattr(main_module, "Client", lambda *_args, **_kwargs: Bot())
    monkeypatch.setattr(main_module, "AsyncMongoClient", MotorClient)
    monkeypatch.setattr(main_module, "Server", FTPServer)
    monkeypatch.setattr(main_module, "MongoDBUserManager", lambda _mongo: object())
    monkeypatch.setattr(main_module, "setup_database_indexes", background)
    monkeypatch.setattr(main_module, "validate_ftp_security", lambda *_args: False)
    monkeypatch.setattr(main_module, "start_http_stream_server", background)
    monkeypatch.setattr(main_module, "garbage_collector", background)
    monkeypatch.setattr(main_module, "stats_reporter", background)
    monkeypatch.setattr(main_module, "staging_scanner", background)
    monkeypatch.setattr(main_module, "folder_watcher", background)
    monkeypatch.setattr(main_module, "cleanup_strm_duplicate_records", forbidden)
    monkeypatch.setattr(main_module, "restore_pending_uploads", forbidden)
    monkeypatch.setattr(main_module, "queued_mongo_scanner", forbidden)
    monkeypatch.setattr(main_module, "upload_worker_parallel", forbidden)
    monkeypatch.setattr(main_module, "upload_small_file_worker", forbidden)
    monkeypatch.setattr(main_module, "STREAM_ONLY", False)
    monkeypatch.setattr(main_module, "CONTROL_ENABLED", False)
    monkeypatch.setattr(main_module, "FTP_SECURITY_MODE", "disabled")
    monkeypatch.setattr(main_module, "TLS_CERTFILE", "")
    monkeypatch.setattr(main_module, "TLS_KEYFILE", "")
    monkeypatch.setattr(main_module, "TLS_REQUIRED", False)
    monkeypatch.setattr(main_module, "TLS_REQUIRE_CLIENT_CERT", False)
    monkeypatch.setattr(main_module, "PASSIVE_PORTS", None)
    monkeypatch.setattr(main_module, "UPLOAD_QUEUE", asyncio.Queue())
    monkeypatch.setenv("SESSIONS_DIR", str(tmp_path / "sessions"))
    monkeypatch.setenv("MONGODB", "mongodb://fake")
    monkeypatch.setenv("MONGO_DATABASE", "nebula-test")
    monkeypatch.setenv("HOST", "127.0.0.1")
    monkeypatch.setenv("PORT", "21210")

    assert await main_module.main() == 0
    assert "ftp-start" in events
    assert "ftp-close" in events
    assert "upload-pipeline-started" not in events


@pytest.mark.parametrize("stream_only", [True, False], ids=["stream-only", "upload-enabled"])
@pytest.mark.asyncio
async def test_main_lifecycle_starts_services_and_stops_resources(monkeypatch, tmp_path, stream_only):
    events = []

    class ObservedUploadQueue(DualLaneUploadQueue):
        def __init__(self):
            super().__init__()
            self.join_started = asyncio.Event()

        async def join(self):
            self.join_started.set()
            await super().join()

    class Bot:
        def __init__(self, name, **kwargs):
            self.name = name
            self.options = kwargs

        async def start(self):
            events.append("bot-start")

        async def stop(self):
            events.append("bot-stop")

    class Files:
        def __init__(self):
            self.docs = []

        async def count_documents(self, _query):
            return 0

    class Database:
        def __init__(self):
            self.files = Files()

    database = Database()

    class MotorClient:
        def __init__(self, uri, **kwargs):
            events.append(("mongo-connect", uri, kwargs["w"]))

        def __getitem__(self, name):
            events.append(("mongo-database", name))
            return database

        async def close(self):
            events.append("mongo-close")

    class FTPServer:
        connections = set()

        def __init__(self, user_manager, path_io, **kwargs):
            events.append(("ftp-construct", kwargs["security_mode"]))

        async def start(self, host, port):
            events.append(("ftp-start", host, port))

        async def serve_forever(self):
            events.append("ftp-serve")

        async def close(self):
            events.append("ftp-close")

    class HTTPServer:
        def close(self):
            events.append("http-close")

        async def wait_closed(self):
            events.append("http-wait-closed")

    async def background(*_args, **_kwargs):
        events.append("background-task")
        await asyncio.Future()

    async def setup_indexes(*_args, **_kwargs):
        events.append("indexes")

    async def cleanup_duplicates(*_args, **_kwargs):
        events.append("cleanup-duplicates")

    async def watch_folders(*_args, **_kwargs):
        events.append("folder-watcher")
        await asyncio.Future()

    async def restore_uploads(*_args, **_kwargs):
        events.append("restore-pending-uploads")

    async def queued_scanner(*_args, **_kwargs):
        events.append("queued-mongo-scanner")
        await asyncio.Future()

    async def upload_worker(*_args, **_kwargs):
        events.append("upload-worker")
        await asyncio.Future()

    async def small_upload_worker(*_args, **_kwargs):
        events.append("small-upload-worker")
        await asyncio.Future()

    async def folder_watcher(_mongo):
        events.append("folder-watcher")

    async def cleanup_records(_mongo):
        events.append("queue-cleanup")

    async def restore_uploads(_mongo):
        events.append("queue-restore")

    async def queued_scanner(_mongo, **_kwargs):
        events.append("queued-scanner")

    async def upload_worker(*_args):
        events.append("upload-worker")

    async def small_upload_worker(*_args):
        events.append("small-upload-worker")

    async def start_http(_mongo, _bots):
        events.append("http-start")
        return HTTPServer()

    monkeypatch.setattr(main_module, "get_required_config", lambda: (123, "hash", ["token"]))
    monkeypatch.setattr(main_module, "Client", Bot)
    monkeypatch.setattr(main_module, "AsyncMongoClient", MotorClient)
    monkeypatch.setattr(main_module, "Server", FTPServer)
    monkeypatch.setattr(main_module, "MongoDBUserManager", lambda _mongo: object())
    monkeypatch.setattr(main_module, "resolve_channel", lambda _bot: asyncio.sleep(0, result="channel"))
    monkeypatch.setattr(main_module, "setup_database_indexes", setup_indexes)
    monkeypatch.setattr(main_module, "validate_ftp_security", lambda *_args: False)
    monkeypatch.setattr(main_module, "start_http_stream_server", start_http)
    monkeypatch.setattr(main_module, "garbage_collector", background)
    monkeypatch.setattr(main_module, "stats_reporter", background)
    monkeypatch.setattr(main_module, "staging_scanner", background)
    monkeypatch.setattr(main_module, "folder_watcher", folder_watcher)
    monkeypatch.setattr(main_module, "cleanup_strm_duplicate_records", cleanup_records)
    monkeypatch.setattr(main_module, "restore_pending_uploads", restore_uploads)
    monkeypatch.setattr(main_module, "queued_mongo_scanner", queued_scanner)
    monkeypatch.setattr(main_module, "upload_worker_parallel", upload_worker)
    monkeypatch.setattr(main_module, "upload_small_file_worker", small_upload_worker)
    monkeypatch.setattr(main_module, "get_upload_worker_count", lambda _count: 1)
    monkeypatch.setattr(main_module, "get_small_upload_worker_count", lambda _count: 1)
    monkeypatch.setattr(main_module, "STREAM_ONLY", stream_only)
    monkeypatch.setattr(main_module, "CONTROL_ENABLED", False)
    monkeypatch.setattr(main_module, "STREAM_HOST", "127.0.0.1")
    monkeypatch.setattr(main_module, "STREAM_PORT", 19091)
    monkeypatch.setattr(main_module, "FTP_SECURITY_MODE", "disabled")
    monkeypatch.setattr(main_module, "TLS_CERTFILE", "")
    monkeypatch.setattr(main_module, "TLS_KEYFILE", "")
    monkeypatch.setattr(main_module, "TLS_REQUIRED", False)
    monkeypatch.setattr(main_module, "TLS_REQUIRE_CLIENT_CERT", False)
    monkeypatch.setattr(main_module, "PASSIVE_PORTS", None)
    queue = ObservedUploadQueue()
    monkeypatch.setattr(main_module, "UPLOAD_QUEUE", queue)
    monkeypatch.setenv("SESSIONS_DIR", str(tmp_path / "sessions"))
    monkeypatch.setenv("MONGODB", "mongodb://fake")
    monkeypatch.setenv("MONGO_DATABASE", "nebula-test")
    monkeypatch.setenv("HOST", "127.0.0.1")
    monkeypatch.setenv("PORT", "21210")
    monkeypatch.setenv("BOT_COUNT", "prior-value")

    if upload_in_flight:
        await queue.put({"path": "active-upload.mkv", "size": 1})
        assert await queue.get() == {"path": "active-upload.mkv", "size": 1}
        assert queue.empty()

        main_task = asyncio.create_task(main_module.main())
        await asyncio.wait_for(queue.join_started.wait(), timeout=1)
        await asyncio.sleep(0)
        assert not main_task.done()
        queue.task_done()
        result = await main_task
    else:
        result = await main_module.main()

    assert result == 0
    assert (tmp_path / "sessions").is_dir()
    assert "bot-start" in events
    assert ("ftp-start", "127.0.0.1", 21210) in events
    assert "http-start" in events
    assert "ftp-close" in events
    assert "http-close" in events
    assert "http-wait-closed" in events
    assert "bot-stop" in events
    assert events.count("mongo-close") == 1
    assert events.index("mongo-close") < events.index("bot-stop")
    assert events.index("ftp-close") < events.index("bot-stop")
    if stream_only:
        assert "queue-cleanup" not in events
        assert "upload-worker" not in events
    else:
        assert events.index("queue-cleanup") < events.index("queue-restore")
        assert "folder-watcher" in events
        assert "queued-scanner" in events
        assert "upload-worker" in events
        assert "small-upload-worker" in events
    assert os.environ["BOT_COUNT"] == "1"


@pytest.mark.asyncio
async def test_main_rejects_ftp_port_collision_and_stops_started_bots(monkeypatch, tmp_path):
    events = []

    class Bot:
        def __init__(self, *_args, **_kwargs):
            pass

        async def start(self):
            events.append("bot-start")

        async def stop(self):
            events.append("bot-stop")

    class MotorClient:
        def __init__(self, *_args, **_kwargs):
            pass

        def __getitem__(self, _name):
            return object()

        async def close(self):
            events.append("mongo-close")

    class FTPServer:
        def __init__(self, *_args, **_kwargs):
            pass

        async def start(self, host, port):
            events.append(("ftp-start", host, port))
            raise OSError(10048, "address already in use")

    async def setup_indexes(_database):
        return None

    async def start_http(_mongo, _bots):
        events.append("http-start")
        raise AssertionError("HTTP stream must not start after FTP bind failure")

    monkeypatch.setattr(main_module, "get_required_config", lambda: (123, "hash", ["token"]))
    monkeypatch.setattr(main_module, "Client", Bot)
    monkeypatch.setattr(main_module, "AsyncMongoClient", MotorClient)
    monkeypatch.setattr(main_module, "Server", FTPServer)
    monkeypatch.setattr(main_module, "MongoDBUserManager", lambda _mongo: object())
    monkeypatch.setattr(main_module, "resolve_channel", lambda _bot: asyncio.sleep(0, result="channel"))
    monkeypatch.setattr(main_module, "setup_database_indexes", setup_indexes)
    monkeypatch.setattr(main_module, "validate_ftp_security", lambda *_args: False)
    monkeypatch.setattr(main_module, "start_http_stream_server", start_http)
    monkeypatch.setattr(main_module, "STREAM_ONLY", False)
    monkeypatch.setattr(main_module, "FTP_SECURITY_MODE", "disabled")
    monkeypatch.setattr(main_module, "TLS_CERTFILE", "")
    monkeypatch.setattr(main_module, "TLS_KEYFILE", "")
    monkeypatch.setattr(main_module, "TLS_REQUIRED", False)
    monkeypatch.setattr(main_module, "TLS_REQUIRE_CLIENT_CERT", False)
    monkeypatch.setattr(main_module, "PASSIVE_PORTS", None)
    monkeypatch.setenv("SESSIONS_DIR", str(tmp_path / "sessions"))
    monkeypatch.setenv("MONGODB", "mongodb://fake")
    monkeypatch.setenv("MONGO_DATABASE", "nebula-test")
    monkeypatch.setenv("HOST", "127.0.0.1")
    monkeypatch.setenv("PORT", "21210")

    assert await main_module.main() == 1
    assert ("ftp-start", "127.0.0.1", 21210) in events
    assert "http-start" not in events
    assert events.count("mongo-close") == 1
    assert events.count("bot-start") == 1
    assert events.count("bot-stop") == 1


@pytest.mark.parametrize(
    "failure_stage",
    ["construct", "start", "cleanup", "restore", "cleanup-cancel", "restore-cancel"],
)
@pytest.mark.asyncio
async def test_control_plane_startup_failure_returns_nonzero_after_cleanup(monkeypatch, tmp_path, failure_stage):
    events = []

    class Bot:
        async def start(self):
            events.append("bot-start")

        async def stop(self):
            events.append("bot-stop")

    class MotorClient:
        def __init__(self, *_args, **_kwargs):
            pass

        def __getitem__(self, _name):
            return object()

        async def close(self):
            events.append("mongo-close")

    class FTPServer:
        connections = set()
        disconnect_user = None

        def __init__(self, *_args, **_kwargs):
            self.closed = asyncio.Event()

        async def start(self, *_args):
            events.append("ftp-start")

        async def serve_forever(self):
            await self.closed.wait()

        async def close(self):
            events.append("ftp-close")
            self.closed.set()

    class HTTPServer:
        def close(self):
            events.append("http-close")

        async def wait_closed(self):
            events.append("http-wait-closed")

    class ControlPlane:
        draining = False

        def __init__(self, **_kwargs):
            events.append("control-construct")
            if failure_stage == "construct":
                raise OSError("control socket unavailable")

        async def start(self, *_args):
            events.append("control-start")
            raise ValueError("invalid control configuration")

        async def close(self):
            events.append("control-close")

    async def background(*_args, **_kwargs):
        try:
            await asyncio.Future()
        except asyncio.CancelledError:
            events.append("background-cancelled")
            raise

    async def setup_indexes(*_args, **_kwargs):
        return None

    async def cleanup_records(_mongo):
        events.append("duplicate-cleanup")
        await asyncio.sleep(0)
        if failure_stage == "cleanup-cancel":
            raise asyncio.CancelledError
        if failure_stage == "cleanup":
            raise RuntimeError("duplicate cleanup failed")

    async def restore_uploads(_mongo):
        events.append("restore-uploads")
        await asyncio.sleep(0)
        if failure_stage == "restore-cancel":
            raise asyncio.CancelledError
        if failure_stage == "restore":
            raise RuntimeError("pending restore failed")

    async def close_sessions(_bots):
        events.append("upload-sessions-close")

    monkeypatch.setattr(main_module, "get_required_config", lambda: (123, "hash", ["token"]))
    monkeypatch.setattr(main_module, "Client", lambda *_args, **_kwargs: Bot())
    monkeypatch.setattr(main_module, "AsyncMongoClient", MotorClient)
    monkeypatch.setattr(main_module, "Server", FTPServer)
    monkeypatch.setattr(main_module, "MongoDBUserManager", lambda _mongo: object())
    monkeypatch.setattr(main_module, "resolve_channel", lambda _bot: asyncio.sleep(0, result="channel"))
    monkeypatch.setattr(main_module, "setup_database_indexes", setup_indexes)
    monkeypatch.setattr(main_module, "validate_ftp_security", lambda *_args: False)
    monkeypatch.setattr(main_module, "start_http_stream_server", lambda *_args: asyncio.sleep(0, result=HTTPServer()))
    monkeypatch.setattr(main_module, "garbage_collector", background)
    monkeypatch.setattr(main_module, "stats_reporter", background)
    monkeypatch.setattr(main_module, "staging_scanner", background)
    monkeypatch.setattr(main_module, "folder_watcher", background)
    monkeypatch.setattr(main_module, "cleanup_strm_duplicate_records", cleanup_records)
    monkeypatch.setattr(main_module, "restore_pending_uploads", restore_uploads)
    monkeypatch.setattr(main_module, "FeederSupervisor", lambda *_args, **_kwargs: object())
    monkeypatch.setattr(main_module, "ControlPlane", ControlPlane)
    monkeypatch.setattr(main_module, "close_upload_sessions", close_sessions)
    monkeypatch.setattr(main_module, "STREAM_ONLY", failure_stage in ("construct", "start"))
    monkeypatch.setattr(main_module, "CONTROL_ENABLED", True)
    monkeypatch.setattr(main_module, "FTP_SECURITY_MODE", "disabled")
    monkeypatch.setattr(main_module, "TLS_CERTFILE", "")
    monkeypatch.setattr(main_module, "TLS_KEYFILE", "")
    monkeypatch.setattr(main_module, "TLS_REQUIRED", False)
    monkeypatch.setattr(main_module, "TLS_REQUIRE_CLIENT_CERT", False)
    monkeypatch.setattr(main_module, "PASSIVE_PORTS", None)
    monkeypatch.setattr(main_module, "UPLOAD_QUEUE", asyncio.Queue())
    monkeypatch.setenv("SESSIONS_DIR", str(tmp_path / "sessions"))
    monkeypatch.setenv("MONGODB", "mongodb://fake")
    monkeypatch.setenv("MONGO_DATABASE", "nebula-test")
    monkeypatch.setenv("HOST", "127.0.0.1")
    monkeypatch.setenv("PORT", "21210")

    if failure_stage.endswith("-cancel"):
        with pytest.raises(asyncio.CancelledError):
            await main_module.main()
    else:
        assert await main_module.main() == 1
    assert "ftp-close" in events
    assert "http-close" in events
    assert "http-wait-closed" in events
    assert "upload-sessions-close" in events
    assert "mongo-close" in events
    assert "bot-stop" in events
    assert events.count("mongo-close") == 1
    assert events.index("ftp-close") < events.index("mongo-close") < events.index("bot-stop")
    assert events.index("http-close") < events.index("mongo-close")
    if failure_stage == "start":
        assert "control-close" in events
    if failure_stage in ("cleanup", "restore", "cleanup-cancel", "restore-cancel"):
        assert "duplicate-cleanup" in events
        assert "http-close" in events
        assert "http-wait-closed" in events
        assert "ftp-close" in events
        assert "upload-sessions-close" in events
        assert "mongo-close" in events
        assert "bot-stop" in events
        assert "background-cancelled" in events
        assert events.index("ftp-close") < events.index("mongo-close") < events.index("bot-stop")
        assert events.index("http-close") < events.index("mongo-close")
    if failure_stage in ("cleanup", "cleanup-cancel"):
        assert "restore-uploads" not in events
    if failure_stage in ("restore", "restore-cancel"):
        assert "restore-uploads" in events
