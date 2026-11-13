from __future__ import annotations

import asyncio
import gc
import importlib
from types import SimpleNamespace

import pytest
from pymongo.errors import OperationFailure, ServerSelectionTimeoutError

main = importlib.import_module("main")


def _matches(document, query):
    for key, expected in query.items():
        actual = document.get(key)
        if isinstance(expected, dict) and "$gt" in expected:
            if actual is None or actual <= expected["$gt"]:
                return False
        elif actual != expected:
            return False
    return True


def _apply_update(document, update):
    document.update(update.get("$set", {}))
    for key in update.get("$unset", {}):
        document.pop(key, None)


def _matched_result(matched):
    return SimpleNamespace(matched_count=int(matched))


@pytest.mark.asyncio
async def test_part_retry_stops_before_sending_again_after_lease_loss(monkeypatch, tmp_path):
    sends = []
    lease_checks = []

    async def send_part(*_args, **_kwargs):
        sends.append(True)
        raise TimeoutError("ambiguous Telegram response")

    async def check_lease():
        lease_checks.append(True)
        if len(lease_checks) == 3:
            raise main.UploadLeaseLostError("claim generation changed during retry wait")

    sleeps = []
    async def no_wait(_seconds):
        sleeps.append(True)

    monkeypatch.setattr(main, "MAX_RETRIES", 3)
    monkeypatch.setattr(main, "next_upload_bot_index", lambda _count: 0)
    monkeypatch.setattr(main, "_send_part_on_idle_bot", send_part)
    monkeypatch.setattr(main.asyncio, "sleep", no_wait)

    async def confirmed_absent():
        return main.TelegramPartReconciliation(main.TelegramPartReconciliationStatus.NOT_FOUND)

    with pytest.raises(main.UploadLeaseLostError, match="during retry wait"):
        await main.upload_part_with_retries(
            1,
            [SimpleNamespace(name="bot-a")],
            -100,
            str(tmp_path / "part.bin"),
            "media-uuid",
            0,
            chunk_data=b"bytes",
            lease_check=check_lease,
            reconcile=confirmed_absent,
        )

    assert sends == [True]
    assert len(lease_checks) == 3
    assert sleeps == [True]


@pytest.mark.asyncio
async def test_upload_checkpoint_retries_transient_mongo_failures(monkeypatch):
    attempts = []
    delays = []

    class Files:
        async def update_one(self, query, update):
            attempts.append((query, update))
            if len(attempts) < 3:
                raise TimeoutError("Mongo temporarily unavailable")
            return SimpleNamespace(matched_count=1)

    async def record_delay(delay):
        delays.append(delay)

    monkeypatch.setattr(main.asyncio, "sleep", record_delay)
    query = {"_id": "uploaded-media"}
    update = {"$set": {"parts": [{"part_id": 0}]}}

    await main.persist_upload_checkpoint(
        SimpleNamespace(files=Files()), query, update, filename="media.mkv", worker_id=4
    )

    assert len(attempts) == 3
    assert delays == [1, 2]
    assert all(attempt == (query, update) for attempt in attempts)


@pytest.mark.asyncio
async def test_upload_checkpoint_retries_mongo_connection_failures(monkeypatch):
    attempts = []
    delays = []

    class Files:
        async def update_one(self, _query, _update):
            attempts.append(True)
            if len(attempts) == 1:
                raise ServerSelectionTimeoutError("Mongo unavailable")
            return SimpleNamespace(matched_count=1)

    async def record_delay(delay):
        delays.append(delay)

    monkeypatch.setattr(main.asyncio, "sleep", record_delay)

    await main.persist_upload_checkpoint(
        SimpleNamespace(files=Files()), {"_id": "uploaded-media"}, {"$set": {"status": "completed"}},
        filename="media.mkv", worker_id=4,
    )

    assert len(attempts) == 2
    assert delays == [1]


@pytest.mark.asyncio
async def test_upload_checkpoint_does_not_retry_permanent_mongo_errors(monkeypatch):
    attempts = []
    delays = []

    class Files:
        async def update_one(self, _query, _update):
            attempts.append(True)
            raise OperationFailure("not authorized")

    async def record_delay(delay):
        delays.append(delay)

    monkeypatch.setattr(main.asyncio, "sleep", record_delay)

    with pytest.raises(OperationFailure, match="not authorized"):
        await main.persist_upload_checkpoint(
            SimpleNamespace(files=Files()), {"_id": "uploaded-media"}, {"$set": {"status": "completed"}},
            filename="media.mkv", worker_id=4,
        )

    assert len(attempts) == 1
    assert delays == []


@pytest.mark.asyncio
async def test_upload_checkpoint_rejects_missing_media_record_without_retry(monkeypatch):
    attempts = []
    delays = []

    class Files:
        async def update_one(self, _query, _update):
            attempts.append(True)
            return SimpleNamespace(matched_count=0)

    async def record_delay(delay):
        delays.append(delay)

    monkeypatch.setattr(main.asyncio, "sleep", record_delay)

    with pytest.raises(RuntimeError, match="matched no media record"):
        await main.persist_upload_checkpoint(
            SimpleNamespace(files=Files()), {"_id": "deleted-media"}, {"$set": {"status": "completed"}},
            filename="media.mkv", worker_id=4,
        )

    assert attempts == [True]
    assert delays == []


@pytest.mark.asyncio
@pytest.mark.parametrize("final_checkpoint_matches", [True, False])
async def test_parallel_upload_worker_respects_final_checkpoint_result(
    monkeypatch, tmp_path, final_checkpoint_matches
):
    media = tmp_path / "episode.mkv"
    media.write_bytes(b"abcdefghij")
    file_doc = {"_id": "file-1", "status": "queued", "parts": []}
    updates = []
    claims = []
    uploaded = []
    removed = []
    read_waits = []

    class Files:
        async def find_one(self, query):
            return file_doc

        async def find_one_and_update(self, query, update, *, return_document):
            claims.append((query, update, return_document))
            if not _matches(file_doc, {key: value for key, value in query.items() if key != "status"}):
                return None
            if file_doc.get("status") not in query["status"]["$in"]:
                return None
            _apply_update(file_doc, update)
            return file_doc

        async def update_one(self, query, update):
            updates.append((query, update))
            if update.get("$set", {}).get("status") == "completed" and not final_checkpoint_matches:
                return SimpleNamespace(matched_count=0)
            return SimpleNamespace(matched_count=1)

    queue = asyncio.Queue()
    monkeypatch.setattr(main, "UPLOAD_QUEUE", queue)
    monkeypatch.setattr(main, "ACTIVE_UPLOADS", set())
    monkeypatch.setattr(main, "UPLOAD_CHECKPOINT_JOURNAL", None)
    monkeypatch.setattr(main, "CHUNK_SIZE", 4)
    monkeypatch.setattr(main, "PART_WORKERS_PER_FILE", 2)
    monkeypatch.setattr(main, "classify_media_type", lambda *_args: "series")
    monkeypatch.setattr(main, "build_part_caption", lambda *_args: "caption")

    async def resolve_parent(*_args):
        return "Series"

    async def log_state(*_args):
        return None

    async def prefill_readahead(path, total_parts, read_queue, *_args):
        with open(path, "rb") as source:
            for part_num in range(total_parts):
                await read_queue.put((part_num, source.read(main.CHUNK_SIZE)))
        await read_queue.put(None)

    monkeypatch.setattr(main, "resolve_media_parent", resolve_parent)
    monkeypatch.setattr(main, "log_queue_state", log_state)
    monkeypatch.setattr(main, "_readahead_producer", prefill_readahead)
    monkeypatch.setattr(main, "safe_remove_staging_file", lambda path, **_kwargs: removed.append(path))
    monkeypatch.setattr(main.Metrics, "log_success", lambda size: uploaded.append(("success", size)))
    monkeypatch.setattr(main.Metrics, "log_fail", lambda: uploaded.append(("failure", None)))
    class StableUUID:
        hex = "lease-token"

        def __str__(self):
            return "stable-uuid"

    monkeypatch.setattr(main.uuid, "uuid4", StableUUID)

    original_wait = main.asyncio.wait

    async def count_read_waits(*args, **kwargs):
        read_waits.append(None)
        return await original_wait(*args, **kwargs)

    monkeypatch.setattr(main.asyncio, "wait", count_read_waits)

    async def upload_part(_worker_id, _bots, _chat, _path, file_uuid, part_num, chunk_data, *_args, **_kwargs):
        uploaded.append((part_num, chunk_data, file_uuid))
        return {
            "part_id": part_num,
            "file_size": len(chunk_data),
            "chunk_name": f"{file_uuid}.part_{part_num:03d}",
            "bot_name": "bot-a",
        }

    monkeypatch.setattr(main, "upload_part_with_retries", upload_part)
    await queue.put({"path": str(media), "filename": media.name, "parent": "Series"})
    worker = asyncio.create_task(
        main.upload_worker_parallel([SimpleNamespace(name="bot-a")], -100, SimpleNamespace(files=Files()), 7)
    )

    try:
        await asyncio.wait_for(queue.join(), timeout=3)
    finally:
        worker.cancel()
        with pytest.raises(asyncio.CancelledError):
            await worker

    assert len(claims) == 1
    assert [entry[:2] for entry in uploaded if isinstance(entry[0], int)] == [
        (0, b"abcd"),
        (1, b"efgh"),
        (2, b"ij"),
    ]
    assert len(read_waits) < 3
    assert len([update for _query, update in updates if "$set" in update and "status" not in update["$set"]]) == 2
    final_update = next(
        update for _query, update in updates if update.get("$set", {}).get("status") == "completed"
    )
    assert final_update["$set"]["part_count"] == 3
    assert final_update["$set"]["size"] == 10
    assert final_update["$set"]["obfuscated_id"] == "stable-uuid"
    assert final_update["$unset"] == {"uploadId": 1, "local_path": 1}
    if final_checkpoint_matches:
        assert uploaded[-1] == ("success", 10)
        assert removed == [str(media)]
    else:
        assert uploaded[-1] == ("failure", None)
        assert removed == []
        assert media.exists()
    assert str(media) not in main.ACTIVE_UPLOADS


@pytest.mark.asyncio
async def test_parallel_upload_checkpoints_successful_sibling_before_retry(monkeypatch, tmp_path):
    media = tmp_path / "partial-episode.mkv"
    media.write_bytes(b"abcdefgh")
    file_doc = {"_id": "partial-file", "name": media.name, "status": "queued", "parts": []}
    updates = []
    attempts = []
    later_part_succeeded = asyncio.Event()
    failed_status_saved = asyncio.Event()
    removed = []

    class Files:
        async def find_one(self, _query):
            return file_doc

        async def find_one_and_update(self, _query, update, *, return_document):
            file_doc.update(update.get("$set", {}))
            return file_doc

        async def update_one(self, query, update):
            updates.append((query, update))
            file_doc.update(update.get("$set", {}))
            for key in update.get("$unset", {}):
                file_doc.pop(key, None)
            if file_doc.get("status") == "failed":
                failed_status_saved.set()
            return SimpleNamespace(matched_count=1)

    class Admission:
        async def close(self):
            return None

    async def resolve_parent(*_args):
        return "Series"

    async def log_state(*_args):
        return None

    async def upload_part(_worker_id, _bots, _chat, _path, file_uuid, part_num, payload, *_args, **_kwargs):
        attempts.append(part_num)
        if part_num == 0 and attempts.count(0) == 1:
            await later_part_succeeded.wait()
            raise RuntimeError("simulated earlier part failure")
        if part_num == 1 and attempts.count(1) == 1:
            later_part_succeeded.set()
        return {
            "part_id": part_num,
            "tg_file": f"tg-file-{part_num}",
            "tg_message": part_num + 100,
            "file_size": len(payload),
            "chunk_name": f"{file_uuid}.part_{part_num:03d}",
            "bot_name": "bot-a",
        }

    queue = asyncio.Queue()
    monkeypatch.setattr(main, "UPLOAD_QUEUE", queue)
    monkeypatch.setattr(main, "ACTIVE_UPLOADS", set())
    monkeypatch.setattr(main, "CHUNK_SIZE", 4)
    monkeypatch.setattr(main, "PART_WORKERS_PER_FILE", 2)
    monkeypatch.setattr(main, "resolve_media_parent", resolve_parent)
    monkeypatch.setattr(main, "log_queue_state", log_state)
    monkeypatch.setattr(main, "acquire_worker_upload_admission", lambda *_args: _admission())
    monkeypatch.setattr(main, "classify_media_type", lambda *_args: "series")
    monkeypatch.setattr(main, "build_part_caption", lambda *_args: "caption")
    monkeypatch.setattr(main, "upload_part_with_retries", upload_part)
    monkeypatch.setattr(main, "safe_remove_staging_file", lambda path, **_kwargs: removed.append(path))
    monkeypatch.setattr(main.Metrics, "log_fail", lambda: None)
    monkeypatch.setattr(main.Metrics, "log_success", lambda _size: None)

    async def _admission():
        return Admission()

    task = {"path": str(media), "filename": media.name, "parent": "Series"}
    await queue.put(task)
    worker = asyncio.create_task(
        main.upload_worker_parallel([SimpleNamespace(name="bot-a")], -100, SimpleNamespace(files=Files()), 12)
    )
    try:
        await asyncio.wait_for(failed_status_saved.wait(), timeout=3)
        await asyncio.wait_for(queue.join(), timeout=3)
        assert [part["part_id"] for part in file_doc["parts"]] == [1]

        file_doc["status"] = "queued"
        await queue.put(task)
        await asyncio.wait_for(queue.join(), timeout=3)
    finally:
        worker.cancel()
        with pytest.raises(asyncio.CancelledError):
            await worker

    assert attempts == [0, 1, 0]
    assert file_doc["status"] == "completed"
    assert [part["part_id"] for part in file_doc["parts"]] == [0, 1]
    assert removed == [str(media)]


@pytest.mark.asyncio
async def test_parallel_upload_worker_cancels_blocked_readahead_after_upload_failure(monkeypatch, tmp_path):
    media = tmp_path / "large-episode.mkv"
    media.write_bytes(b"x" * 40)
    file_doc = {"_id": "file-fail", "status": "queued", "parts": []}
    updates = []
    producer_tasks = []
    sibling_started = asyncio.Event()
    sibling_cancelled = asyncio.Event()
    upload_tasks = []
    failed_updates_after_siblings_stopped = []

    class Files:
        async def find_one(self, _query):
            return file_doc

        async def find_one_and_update(self, _query, _update, *, return_document):
            _apply_update(file_doc, _update)
            return file_doc

        async def update_one(self, query, update):
            updates.append((query, update))
            return SimpleNamespace(matched_count=1)

    queue = asyncio.Queue()
    original_producer = main._readahead_producer

    async def track_producer(*args, **kwargs):
        producer_tasks.append(asyncio.current_task())
        await original_producer(*args, **kwargs)

    async def resolve_parent(*_args):
        return "Series"

    async def log_state(*_args):
        return None

    async def fail_upload(_worker_id, _bots, _chat_id, _path, _uuid, part_num, *_args, **_kwargs):
        upload_tasks.append(asyncio.current_task())
        if part_num == 0:
            await asyncio.wait_for(sibling_started.wait(), timeout=1)
            raise RuntimeError("simulated Telegram failure")
        sibling_started.set()
        try:
            await asyncio.Event().wait()
        finally:
            sibling_cancelled.set()

    monkeypatch.setattr(main, "UPLOAD_QUEUE", queue)
    monkeypatch.setattr(main, "ACTIVE_UPLOADS", set())
    monkeypatch.setattr(main, "CHUNK_SIZE", 4)
    monkeypatch.setattr(main, "PART_WORKERS_PER_FILE", 2)
    monkeypatch.setattr(main, "_readahead_producer", track_producer)
    monkeypatch.setattr(main, "resolve_media_parent", resolve_parent)
    monkeypatch.setattr(main, "classify_media_type", lambda *_args: "series")
    monkeypatch.setattr(main, "build_part_caption", lambda *_args: "caption")
    monkeypatch.setattr(main, "log_queue_state", log_state)
    monkeypatch.setattr(main, "upload_part_with_retries", fail_upload)
    monkeypatch.setattr(main.Metrics, "log_fail", lambda: None)
    await queue.put({"path": str(media), "filename": media.name, "parent": "Series"})
    worker = asyncio.create_task(
        main.upload_worker_parallel([SimpleNamespace(name="bot")], -100, SimpleNamespace(files=Files()), 8)
    )

    try:
        await asyncio.wait_for(queue.join(), timeout=3)
        await asyncio.sleep(0)
        assert sibling_started.is_set()
        assert sibling_cancelled.is_set(), "sibling upload must stop before the failed item is released"
        assert failed_updates_after_siblings_stopped == [True]
        assert all(task.done() for task in upload_tasks)
        assert len(producer_tasks) == 1
        assert producer_tasks[0].done(), "read-ahead producer must not outlive a failed upload"
        assert any(update.get("$set", {}).get("status") == "failed" for _query, update in updates)
        assert str(media) not in main.ACTIVE_UPLOADS
    finally:
        worker.cancel()
        with pytest.raises(asyncio.CancelledError):
            await worker
        for producer in producer_tasks:
            if not producer.done():
                producer.cancel()
        if producer_tasks:
            await asyncio.gather(*producer_tasks, return_exceptions=True)
        for task in upload_tasks:
            if not task.done():
                task.cancel()
        if upload_tasks:
            await asyncio.gather(*upload_tasks, return_exceptions=True)


@pytest.mark.asyncio
async def test_parallel_upload_worker_records_readahead_read_failure_and_releases_file(monkeypatch, tmp_path):
    media = tmp_path / "unreadable-episode.mkv"
    media.write_bytes(b"x" * 40)
    file_doc = {"_id": "file-read-fail", "status": "queued", "parts": []}
    updates = []

    class Files:
        async def find_one(self, _query):
            return file_doc

        async def find_one_and_update(self, _query, _update, *, return_document):
            return file_doc

        async def update_one(self, query, update):
            updates.append((query, update))
            return SimpleNamespace(matched_count=1)

    async def fail_readahead(*_args, **_kwargs):
        raise OSError("simulated disk read failure")

    async def resolve_parent(*_args):
        return "Series"

    async def log_state(*_args):
        return None

    queue = asyncio.Queue()
    monkeypatch.setattr(main, "UPLOAD_QUEUE", queue)
    monkeypatch.setattr(main, "ACTIVE_UPLOADS", set())
    monkeypatch.setattr(main, "CHUNK_SIZE", 4)
    monkeypatch.setattr(main, "PART_WORKERS_PER_FILE", 2)
    monkeypatch.setattr(main, "_readahead_producer", fail_readahead)
    monkeypatch.setattr(main, "resolve_media_parent", resolve_parent)
    monkeypatch.setattr(main, "log_queue_state", log_state)
    monkeypatch.setattr(main.Metrics, "log_fail", lambda: None)
    await queue.put({"path": str(media), "filename": media.name, "parent": "Series"})
    worker = asyncio.create_task(
        main.upload_worker_parallel([SimpleNamespace(name="bot")], -100, SimpleNamespace(files=Files()), 9)
    )

    try:
        await asyncio.wait_for(queue.join(), timeout=3)
        assert any(
            update.get("$set", {}).get("status") == "failed"
            and "simulated disk read failure" in update["$set"].get("failed_reason", "")
            for _query, update in updates
        )
        assert str(media) not in main.ACTIVE_UPLOADS
    finally:
        worker.cancel()
        with pytest.raises(asyncio.CancelledError):
            await worker


@pytest.mark.asyncio
async def test_parallel_upload_worker_retrieves_readahead_error_when_upload_fails(monkeypatch, tmp_path):
    media = tmp_path / "concurrent-failure.mkv"
    media.write_bytes(b"x" * 40)
    file_doc = {"_id": "file-concurrent-fail", "status": "queued", "parts": []}
    updates = []
    producer_can_fail = asyncio.Event()
    producer_failed = asyncio.Event()
    unhandled_task_errors = []

    class Files:
        async def find_one(self, _query):
            return file_doc

        async def find_one_and_update(self, _query, _update, *, return_document):
            return file_doc

        async def update_one(self, query, update):
            updates.append((query, update))
            return SimpleNamespace(matched_count=1)

    async def fail_after_batch(_path, _total_parts, queue, *_args, **_kwargs):
        await queue.put((0, b"xxxx"))
        await queue.put((1, b"xxxx"))
        await producer_can_fail.wait()
        producer_failed.set()
        raise OSError("simulated concurrent read failure")

    async def resolve_parent(*_args):
        return "Series"

    async def log_state(*_args):
        return None

    async def fail_upload(*_args, **_kwargs):
        producer_can_fail.set()
        raise RuntimeError("simulated upload failure")

    queue = asyncio.Queue()
    loop = asyncio.get_running_loop()
    original_exception_handler = loop.get_exception_handler()
    loop.set_exception_handler(lambda _loop, context: unhandled_task_errors.append(context))
    monkeypatch.setattr(main, "UPLOAD_QUEUE", queue)
    monkeypatch.setattr(main, "ACTIVE_UPLOADS", set())
    monkeypatch.setattr(main, "CHUNK_SIZE", 4)
    monkeypatch.setattr(main, "PART_WORKERS_PER_FILE", 2)
    monkeypatch.setattr(main, "_readahead_producer", fail_after_batch)
    monkeypatch.setattr(main, "resolve_media_parent", resolve_parent)
    monkeypatch.setattr(main, "log_queue_state", log_state)
    monkeypatch.setattr(main, "classify_media_type", lambda *_args: "series")
    monkeypatch.setattr(main, "build_part_caption", lambda *_args: "caption")
    monkeypatch.setattr(main, "upload_part_with_retries", fail_upload)
    monkeypatch.setattr(main.Metrics, "log_fail", lambda: None)
    await queue.put({"path": str(media), "filename": media.name, "parent": "Series"})
    worker = asyncio.create_task(
        main.upload_worker_parallel([SimpleNamespace(name="bot")], -100, SimpleNamespace(files=Files()), 10)
    )

    try:
        await asyncio.wait_for(producer_failed.wait(), timeout=3)
        await asyncio.wait_for(queue.join(), timeout=3)
        worker.cancel()
        with pytest.raises(asyncio.CancelledError):
            await worker
        gc.collect()
        assert any(update.get("$set", {}).get("status") == "failed" for _query, update in updates)
        assert str(media) not in main.ACTIVE_UPLOADS
        assert not any("Task exception was never retrieved" in context.get("message", "") for context in unhandled_task_errors)
    finally:
        loop.set_exception_handler(original_exception_handler)
        if not worker.done():
            worker.cancel()
            with pytest.raises(asyncio.CancelledError):
                await worker


@pytest.mark.asyncio
async def test_parallel_upload_cancel_during_checkpoint_retry_keeps_source_and_releases_worker(
    monkeypatch, tmp_path
):
    media = tmp_path / "retry-episode.mkv"
    media.write_bytes(b"x" * 40)
    file_doc = {"_id": "retry-file", "status": "queued", "parts": []}
    retry_wait_started = asyncio.Event()
    producer_tasks = []
    producer_cancellations = []
    failed_updates = []
    removed = []
    admission_closes = []
    original_producer = main._readahead_producer

    class Files:
        async def find_one(self, _query):
            return file_doc

        async def find_one_and_update(self, _query, _update, *, return_document):
            return file_doc

        async def update_one(self, query, update):
            failed_updates.append((query, update))
            raise TimeoutError("simulated Mongo checkpoint outage")

    class Admission:
        async def close(self):
            admission_closes.append(True)

    async def track_producer(*args, **kwargs):
        producer_tasks.append(asyncio.current_task())
        try:
            await original_producer(*args, **kwargs)
        except asyncio.CancelledError:
            producer_cancellations.append(True)
            raise

    async def retry_sleep(_delay):
        retry_wait_started.set()
        await asyncio.Event().wait()

    async def resolve_parent(*_args):
        return "Series"

    async def log_state(*_args):
        return None

    async def upload_part(_worker_id, _bots, _chat, _path, file_uuid, part_num, payload, *_args, **_kwargs):
        return {
            "part_id": part_num,
            "file_size": len(payload),
            "chunk_name": f"{file_uuid}.part_{part_num:03d}",
            "bot_name": "bot-a",
        }

    queue = asyncio.Queue()
    monkeypatch.setattr(main, "UPLOAD_QUEUE", queue)
    monkeypatch.setattr(main, "ACTIVE_UPLOADS", set())
    monkeypatch.setattr(main, "CHUNK_SIZE", 4)
    monkeypatch.setattr(main, "PART_WORKERS_PER_FILE", 2)
    monkeypatch.setattr(main, "_readahead_producer", track_producer)
    monkeypatch.setattr(main, "resolve_media_parent", resolve_parent)
    monkeypatch.setattr(main, "log_queue_state", log_state)
    monkeypatch.setattr(main, "acquire_worker_upload_admission", lambda *_args: _admission())
    monkeypatch.setattr(main.asyncio, "sleep", retry_sleep)
    monkeypatch.setattr(main, "classify_media_type", lambda *_args: "series")
    monkeypatch.setattr(main, "build_part_caption", lambda *_args: "caption")
    monkeypatch.setattr(main, "upload_part_with_retries", upload_part)
    monkeypatch.setattr(main, "safe_remove_staging_file", lambda path, **_kwargs: removed.append(path))
    monkeypatch.setattr(main.Metrics, "log_fail", lambda: None)

    async def _admission():
        return Admission()

    await queue.put({"path": str(media), "filename": media.name, "parent": "Series"})
    worker = asyncio.create_task(
        main.upload_worker_parallel([SimpleNamespace(name="bot-a")], -100, SimpleNamespace(files=Files()), 11)
    )

    try:
        await asyncio.wait_for(retry_wait_started.wait(), timeout=3)
        worker.cancel()
        with pytest.raises(asyncio.CancelledError):
            await worker
        await asyncio.wait_for(queue.join(), timeout=1)
    finally:
        if not worker.done():
            worker.cancel()
            await asyncio.gather(worker, return_exceptions=True)
        for producer in producer_tasks:
            if not producer.done():
                producer.cancel()
        if producer_tasks:
            await asyncio.gather(*producer_tasks, return_exceptions=True)

    assert failed_updates
    assert removed == []
    assert media.exists()
    assert admission_closes == [True]
    assert str(media) not in main.ACTIVE_UPLOADS
    assert producer_tasks and producer_tasks[0].done()
    assert producer_cancellations == [True]


@pytest.mark.asyncio
async def test_small_file_worker_uploads_single_payload_and_persists_completion(monkeypatch, tmp_path):
    result = await _run_small_file_worker(monkeypatch, tmp_path, fail_upload=False)

    assert result["payloads"] == [("S3", b"cover-bytes", 0)]
    final_update = result["updates"][-1][1]
    assert final_update["$set"]["status"] == "completed"
    assert final_update["$set"]["part_count"] == 1
    assert final_update["$set"]["size"] == len(b"cover-bytes")
    assert final_update["$unset"] == {
        "worker_id": 1,
        "lease_id": 1,
        "lease_until": 1,
        "heartbeat_at": 1,
        "uploadId": 1,
        "local_path": 1,
    }
    assert result["removed"] == [result["path"]]
    assert result["metrics"] == [("success", len(b"cover-bytes"))]
    assert result["path"] not in main.ACTIVE_UPLOADS


@pytest.mark.asyncio
async def test_small_file_worker_marks_upload_failure_without_deleting_source(monkeypatch, tmp_path):
    result = await _run_small_file_worker(monkeypatch, tmp_path, fail_upload=True)

    assert any(update.get("$set", {}).get("status") == "failed" for _query, update in result["updates"])
    assert result["removed"] == []
    assert result["metrics"] == [("failure", None)]
    assert result["path"] not in main.ACTIVE_UPLOADS


@pytest.mark.asyncio
async def test_small_file_worker_completes_checkpointed_part_without_resending(monkeypatch, tmp_path):
    media = tmp_path / "checkpointed-cover.jpg"
    media.write_bytes(b"cover-bytes")
    checkpoint = {
        "part_id": 0,
        "tg_file": "telegram-file",
        "tg_message": 91,
        "file_size": len(b"cover-bytes"),
        "chunk_name": "existing-upload.part_000",
    }
    result = await _run_small_file_worker(
        monkeypatch, tmp_path, fail_upload=False, existing_parts=[checkpoint]
    )

    assert result["payloads"] == []
    final_update = result["updates"][-1][1]["$set"]
    assert final_update["parts"] == [checkpoint]
    assert final_update["obfuscated_id"] == "existing-upload"
    assert final_update["status"] == "completed"
    assert result["removed"] == [result["path"]]
    assert result["metrics"] == [("success", len(b"cover-bytes"))]


@pytest.mark.asyncio
async def test_small_file_worker_reroutes_file_above_size_limit(monkeypatch, tmp_path):
    media = tmp_path / "misrouted.bin"
    media.write_bytes(b"12345")
    requeued = []

    class Queue:
        def __init__(self):
            self.items = asyncio.Queue()

        async def get_small(self):
            return await self.items.get()

        async def put(self, item):
            requeued.append(item)

        def task_done(self):
            self.items.task_done()

        async def join(self):
            await self.items.join()

    async def unexpected(*_args, **_kwargs):
        pytest.fail("oversized file must be routed without database or Telegram access")

    queue = Queue()
    monkeypatch.setattr(main, "UPLOAD_QUEUE", queue)
    monkeypatch.setattr(main, "ACTIVE_UPLOADS", set())
    monkeypatch.setattr(main, "SMALL_FILE_MAX_BYTES", 4)
    monkeypatch.setattr(main, "resolve_media_parent", unexpected)
    monkeypatch.setattr(main, "upload_part_with_retries", unexpected)
    await queue.items.put({"path": str(media), "filename": media.name, "parent": "Series"})
    worker = asyncio.create_task(main.upload_small_file_worker([object()], -100, object(), 4))

    try:
        await asyncio.wait_for(queue.join(), timeout=3)
    finally:
        worker.cancel()
        with pytest.raises(asyncio.CancelledError):
            await worker

    assert requeued == [{"path": str(media), "filename": media.name, "parent": "Series", "size": 5}]
    assert str(media) not in main.ACTIVE_UPLOADS


@pytest.mark.asyncio
@pytest.mark.parametrize(
    ("case", "expected_find_calls", "expected_removed"),
    [
        ("partial", 0, False),
        ("missing", 0, False),
        ("empty", 0, True),
        ("metadata_missing", 2, False),
    ],
)
async def test_small_file_worker_skips_invalid_staging_inputs(
    monkeypatch, tmp_path, case, expected_find_calls, expected_removed
):
    filename = "unfinished.partial" if case == "partial" else "small.bin"
    media = tmp_path / filename
    if case == "empty":
        media.write_bytes(b"")
    elif case != "missing":
        media.write_bytes(b"content")

    find_calls = []
    removed = []

    class Files:
        async def find_one(self, query):
            find_calls.append(query)
            return None

        async def find_one_and_update(self, *_args, **_kwargs):
            pytest.fail("no metadata may be claimed for invalid staging input")

    async def resolve_parent(*_args):
        return "Series"

    async def log_state(*_args):
        return None

    queue = asyncio.Queue()
    monkeypatch.setattr(main, "UPLOAD_QUEUE", queue)
    monkeypatch.setattr(main, "ACTIVE_UPLOADS", set())
    monkeypatch.setattr(main, "resolve_media_parent", resolve_parent)
    monkeypatch.setattr(main, "log_queue_state", log_state)
    monkeypatch.setattr(main, "safe_remove_staging_file", lambda path, **_kwargs: removed.append(path))
    monkeypatch.setattr(main, "upload_part_with_retries", pytest.fail)
    await queue.put({"path": str(media), "filename": filename, "parent": "Series"})
    worker = asyncio.create_task(main.upload_small_file_worker([object()], -100, SimpleNamespace(files=Files()), 5))

    try:
        await asyncio.wait_for(queue.join(), timeout=3)
    finally:
        worker.cancel()
        with pytest.raises(asyncio.CancelledError):
            await worker

    assert len(find_calls) == expected_find_calls
    assert (removed == [str(media)]) is expected_removed
    assert str(media) not in main.ACTIVE_UPLOADS


async def _run_small_file_worker(monkeypatch, tmp_path, *, fail_upload, existing_parts=None):
    media = tmp_path / "cover.jpg"
    media.write_bytes(b"cover-bytes")
    file_doc = {"_id": "small-file", "status": "queued", "parts": existing_parts or []}
    updates = []
    payloads = []
    removed = []
    metrics = []

    class Files:
        async def find_one(self, _query):
            return file_doc

        async def find_one_and_update(self, _query, _update, *, return_document):
            _apply_update(file_doc, _update)
            return file_doc

        async def update_one(self, query, update):
            updates.append((query, update))
            return SimpleNamespace(matched_count=1)

    async def resolve_parent(*_args):
        return "Books"

    async def log_state(*_args):
        return None

    async def upload_part(worker_id, _bots, _chat, _path, _uuid, part_num, payload, *_args, **_kwargs):
        payloads.append((worker_id, payload, part_num))
        if fail_upload:
            raise RuntimeError("simulated small-file upload failure")
        return {"part_id": part_num, "file_size": len(payload), "bot_name": "bot-a"}

    queue = asyncio.Queue()
    monkeypatch.setattr(main, "UPLOAD_QUEUE", queue)
    monkeypatch.setattr(main, "ACTIVE_UPLOADS", set())
    monkeypatch.setattr(main, "resolve_media_parent", resolve_parent)
    monkeypatch.setattr(main, "classify_media_type", lambda *_args: "book")
    monkeypatch.setattr(main, "build_part_caption", lambda *_args: "caption")
    monkeypatch.setattr(main, "log_queue_state", log_state)
    monkeypatch.setattr(main, "upload_part_with_retries", upload_part)
    monkeypatch.setattr(main, "safe_remove_staging_file", lambda path, **_kwargs: removed.append(path))
    monkeypatch.setattr(main.Metrics, "log_success", lambda size: metrics.append(("success", size)))
    monkeypatch.setattr(main.Metrics, "log_fail", lambda: metrics.append(("failure", None)))
    await queue.put({"path": str(media), "filename": media.name, "parent": "Books"})
    worker = asyncio.create_task(
        main.upload_small_file_worker([SimpleNamespace(name="bot-a")], -100, SimpleNamespace(files=Files()), 3)
    )
    try:
        await asyncio.wait_for(queue.join(), timeout=3)
    finally:
        worker.cancel()
        with pytest.raises(asyncio.CancelledError):
            await worker

    return {
        "path": str(media),
        "updates": updates,
        "payloads": payloads,
        "removed": removed,
        "metrics": metrics,
    }
