import asyncio

try:
    asyncio.get_event_loop()
except RuntimeError:
    asyncio.set_event_loop(asyncio.new_event_loop())

# Garante runtime dependencies antes de qualquer import de pyrogram/pymongo.
# bson abaixo. Importar `tools.check_deps` não carrega módulos de runtime;
# o guard usa packaging para comparar pins e só então verifica os imports.
try:
    from tools.check_deps import ensure_runtime_dependencies as _ensure_deps
    _ensure_deps()
except RuntimeError as exc:
    raise SystemExit(f"[deps] {exc}") from None

import contextlib
import hashlib
import hmac
import inspect
import io
import ipaddress
import json
import logging
import mimetypes
import os
import re
import secrets
import shutil
import signal
import ssl
import stat
import subprocess
import sys
import time
import uuid
from collections import deque
from dataclasses import dataclass
from enum import Enum
from html import escape
from logging.handlers import RotatingFileHandler
from os import environ
from os.path import exists
from pathlib import Path, PurePosixPath
from types import SimpleNamespace
from typing import Any
from urllib.parse import parse_qs, quote, urlsplit
import urllib.request

import aiofiles
import pyrogram.session.internals.msg_id as pyrogram_msg_id
from bson import ObjectId
from pymongo import AsyncMongoClient, ReturnDocument
from pymongo.errors import ConnectionFailure, DuplicateKeyError
from pyrogram import Client, raw, types
from pyrogram import utils as pyrogram_utils
from pyrogram.errors import FilePartMissing, FloodWait, RPCError
import pyrogram.session.internals.msg_id as pyrogram_msg_id


class _NoRedirectHandler(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *_args, **_kwargs):
        return None


_TELEGRAM_TIME_OPENER = urllib.request.build_opener(_NoRedirectHandler())

# Auto-sync time offset com Telegram (previne SecurityCheckMismatch em relógios dessincronizados)
try:
    import email.utils
    import urllib.request
    if environ.get("NEBULA_STREAM_SERVICE") != "1":
        _req = urllib.request.Request('https://api.telegram.org', headers={'User-Agent': 'Mozilla/5.0'})
        with _TELEGRAM_TIME_OPENER.open(_req, timeout=5) as _resp:
            _date_str = _resp.headers.get('Date')
            if _date_str:
                _server_time = email.utils.parsedate_to_datetime(_date_str).timestamp()
                _time_offset = _server_time - time.time()
                if abs(_time_offset) > 1.0:
                    _orig_new = pyrogram_msg_id.MsgId.__new__
                    def _patched_msg_id_new(cls):
                        now = int(time.time() + _time_offset)
                        cls.offset = (cls.offset + 4) if now == cls.last_time else 0
                        msg_id = (now * 2 ** 32) + cls.offset
                        cls.last_time = now
                        return msg_id
                    pyrogram_msg_id.MsgId.__new__ = _patched_msg_id_new
except Exception:
    pass

from control_plane import ControlPlane, FeederSupervisor, validate_ftp_security
from ftp import MongoDBPathIO, MongoDBUserManager, Server
from ftp.common import UPLOAD_QUEUE
from ftp.pathio import MongoDBMemoryIO, Node, is_uploadable_name, movie_folder_score
from ftp.range import parse_range as _parse_range
from ftp.tg import close_upload_sessions, install_reliable_upload, send_document_bot_api
from queue_identity import queue_identity
from tools.mongo_admission import acquire_upload_admission
from tools.logging_safety import SingleLineFormatter


async def acquire_worker_upload_admission(mongo, owner):
    """Acquire a shared lease for each upload running against the Motor database."""
    get_collection = getattr(mongo, "get_collection", None)
    if not callable(get_collection):
        return None
    return await acquire_upload_admission(get_collection("nebula_admission"), owner, logger)

for stream in (sys.stdout, sys.stderr):
    if hasattr(stream, "reconfigure"):
        stream.reconfigure(encoding="utf-8", errors="replace")

pyrogram_utils.MIN_CHANNEL_ID = min(pyrogram_utils.MIN_CHANNEL_ID, -1009999999999)  # type: ignore
install_reliable_upload()

_env_file = environ.get("NEBULA_ENV_FILE", ".env")
if exists(_env_file):
    from dotenv import load_dotenv
    load_dotenv(dotenv_path=_env_file)

# --- CARREGAMENTO DE CONFIGURAÇÕES DO .ENV ---
LOG_LEVEL = environ.get("LOG_LEVEL", "INFO")
LOG_COMPACT_LINES = int(environ.get("LOG_COMPACT_LINES", "1000"))
LOG_CONTEXT_FILE = environ.get("LOG_CONTEXT_FILE", "nebula_context.md")
LOG_MAX_SIZE = max(1, int(environ.get("LOG_MAX_SIZE", "5")))
LOG_BACKUP_COUNT = max(0, int(environ.get("LOG_BACKUP_COUNT", "3")))
MAX_BOT_API_CHUNK_SIZE_MB = 45


def normalize_bot_api_chunk_size_mb(value: int) -> int:
    """Keep multipart requests safely below the standard Telegram Bot API limit."""
    return min(MAX_BOT_API_CHUNK_SIZE_MB, max(1, value))


CHUNK_SIZE_MB = normalize_bot_api_chunk_size_mb(int(environ.get("CHUNK_SIZE_MB", "45")))
TELEGRAM_RECONCILIATION_PAGE_SIZE = 50
TELEGRAM_RECONCILIATION_MAX_MESSAGES = 5000
CHUNK_SIZE = CHUNK_SIZE_MB * 1024 * 1024
MAX_RETRIES = int(environ.get("MAX_RETRIES", "5"))
MAX_STAGING_AGE = int(environ.get("MAX_STAGING_AGE", "3600"))
MAX_WORKERS = int(environ.get("MAX_WORKERS", "4"))
PART_WORKERS_PER_FILE = max(1, int(environ.get("PART_WORKERS_PER_FILE", "2")))
UPLOAD_CONCURRENCY = max(1, int(environ.get("UPLOAD_CONCURRENCY", "8")))
SMALL_FILE_MAX_MB = int(environ.get("SMALL_FILE_MAX_MB", "50"))
SMALL_FILE_MAX_BYTES = SMALL_FILE_MAX_MB * 1024 * 1024
SMALL_WORKERS_CONFIG = int(environ.get("SMALL_WORKERS", "12"))
LARGE_WORKERS_CONFIG = int(environ.get("LARGE_WORKERS", str(MAX_WORKERS)))
if hasattr(UPLOAD_QUEUE, "small_file_max_bytes"):
    UPLOAD_QUEUE.small_file_max_bytes = SMALL_FILE_MAX_BYTES
STREAM_ONLY = environ.get("STREAM_ONLY", "false").lower() in ("1", "true", "yes")
UPLOAD_STATUS_MESSAGES = environ.get("UPLOAD_STATUS_MESSAGES", "false").lower() in ("1", "true", "yes")
STREAM_HOST = environ.get("STREAM_HOST", "127.0.0.1")
STREAM_PORT = int(environ.get("STREAM_PORT", "2122"))
STREAM_TOKEN = environ.get("STREAM_TOKEN", "")
TRANSCODE_CONCURRENCY = max(1, int(environ.get("TRANSCODE_CONCURRENCY", "2")))
_TRANSCODE_SEMAPHORE = None
_TRANSCODE_SEMAPHORE_LOOP = None
STAGING_DIRS = [
    os.path.abspath(path.strip())
    for path in environ.get("STAGING_DIRS", environ.get("STAGING_DIR", "staging")).split(";")
    if path.strip()
]
_UPLOAD_SEMAPHORE = None
_UPLOAD_SEMAPHORE_LOOP = None
UPLOAD_BOT_CURSOR = 0
UPLOAD_CHECKPOINT_JOURNAL: UploadCheckpointJournal | None = None


class UploadCheckpointUnavailableError(RuntimeError):
    """Defer an upload when its durable checkpoint cannot be read or written."""


def get_upload_semaphore():
    global _UPLOAD_SEMAPHORE, _UPLOAD_SEMAPHORE_LOOP
    loop = asyncio.get_running_loop()
    if _UPLOAD_SEMAPHORE is None or _UPLOAD_SEMAPHORE_LOOP is not loop:
        _UPLOAD_SEMAPHORE = asyncio.Semaphore(UPLOAD_CONCURRENCY)
        _UPLOAD_SEMAPHORE_LOOP = loop
    return _UPLOAD_SEMAPHORE


def get_transcode_semaphore():
    global _TRANSCODE_SEMAPHORE, _TRANSCODE_SEMAPHORE_LOOP
    loop = asyncio.get_running_loop()
    if _TRANSCODE_SEMAPHORE is None or _TRANSCODE_SEMAPHORE_LOOP is not loop:
        _TRANSCODE_SEMAPHORE = asyncio.Semaphore(TRANSCODE_CONCURRENCY)
        _TRANSCODE_SEMAPHORE_LOOP = loop
    return _TRANSCODE_SEMAPHORE


def is_loopback_host(host):
    if host.casefold() == "localhost":
        return True
    try:
        return ipaddress.ip_address(host).is_loopback
    except ValueError:
        return False


def get_upload_worker_count(bot_count):
    if bot_count <= 0:
        return 0
    # Each worker uploads one file at a time using PART_WORKERS_PER_FILE parallel parts.
    target_workers = max(1, bot_count // PART_WORKERS_PER_FILE)
    # Do not turn the available bot count into a minimum concurrency: the global
    # semaphore is the configured cap, and workers retain read-ahead buffers even
    # while waiting for it. More workers than this cap waste memory and I/O.
    concurrency_limit = max(1, UPLOAD_CONCURRENCY // PART_WORKERS_PER_FILE)
    limit = max(MAX_WORKERS, LARGE_WORKERS_CONFIG)
    return min(limit, concurrency_limit, target_workers)


def get_small_upload_worker_count(bot_count):
    """Number of dedicated workers for small files (<= 50MB, e.g. .jpg, .png, .nfo, subtitles)."""
    if bot_count <= 0:
        return 0
    configured = int(environ.get("SMALL_WORKERS", str(SMALL_WORKERS_CONFIG)))
    return max(1, min(configured, bot_count))


def next_upload_bot_index(bot_count):
    """Return a process-wide round-robin start index for the next upload part."""
    global UPLOAD_BOT_CURSOR
    if bot_count == 0:
        return 0
    index = UPLOAD_BOT_CURSOR % bot_count
    UPLOAD_BOT_CURSOR = (UPLOAD_BOT_CURSOR + 1) % bot_count
    return index


def get_contiguous_uploaded_parts(parts, total_parts=None):
    by_id = {part.get("part_id"): part for part in parts or []}
    if total_parts is None:
        total_parts = max(by_id, default=-1) + 1
    completed = []
    for part_id in range(total_parts):
        part = by_id.get(part_id)
        if not part or not part.get("tg_file") or int(part.get("file_size") or 0) <= 0:
            break
        completed.append(part)
    return completed


def get_uploaded_parts_by_id(parts, total_parts, total_size):
    completed = {}
    for part in parts or []:
        try:
            part_id = int(part.get("part_id"))
            file_size = int(part.get("file_size") or 0)
        except (TypeError, ValueError):
            continue
        expected_size = min(CHUNK_SIZE, total_size - part_id * CHUNK_SIZE)
        if (
            0 <= part_id < total_parts
            and part.get("tg_file")
            and file_size == expected_size
            and part_id not in completed
        ):
            completed[part_id] = {**part, "part_id": part_id}
    return [completed[part_id] for part_id in sorted(completed)]


async def _wait_for_streaming(bot):
    active_streams = getattr(bot, "_nebula_streams", 0)
    while isinstance(active_streams, int) and active_streams > 0:
        await asyncio.sleep(0.1)
        active_streams = getattr(bot, "_nebula_streams", 0)


EPISODE_FILENAME_RE = re.compile(
    r"(?i)\b(?:s\d{1,2}[ ._-]*e\d{1,3}|\d{1,2}x\d{1,3})\b"
)
ADULT_FILENAME_RE = re.compile(r"(?i)\b(?:porno|porn|xxx|hentai|adulto)\b")
LIBRARY_CATEGORIES = {
    "filmes", "series", "porno", "animações", "animacoes", "doramas", "novelas",
}


def library_category(parent: str) -> str | None:
    """Return the exact library category encoded by ``/user/<category>/...``."""
    if not isinstance(parent, str):
        return None
    parts = [part for part in parent.strip("/").split("/") if part]
    if len(parts) < 2:
        return None
    category = parts[1].casefold()
    if category in LIBRARY_CATEGORIES:
        return category
    return None


def classify_media_type(parent: str, filename: str) -> str:
    """Classifica deterministicamente o tipo da mídia: 'SERIE', 'PORNO' ou 'FILME'.

    The library root is authoritative. Filename heuristics only promote a file
    to a series when it contains an explicit episode identity; words such as
    ``season`` or ``temporada`` are valid movie titles and must not be enough.
    """
    category = library_category(parent)
    if category == "porno" or ADULT_FILENAME_RE.search(filename or ""):
        return "PORNO"
    if category == "series" or EPISODE_FILENAME_RE.search(filename or ""):
        return "SERIE"
    return "FILME"


def build_part_caption(media_type: str, filename: str, part_num: int, total_parts: int, file_uuid: str, real_size: int, source_sha256: str | None = None) -> str:
    """Gera legenda estruturada para visualização e reconstrução a partir do Telegram."""
    size_mb = real_size / (1024 * 1024) if real_size else 0
    prefix = f"[NEBULA] TIPO: {media_type} | MIDIA: "
    digest_marker = f" | SHA256: {source_sha256.lower()}" if source_sha256 else ""
    suffix = f" | PARTE: {part_num + 1}/{total_parts} | UUID: {file_uuid} | TAM: {size_mb:.1f}MB{digest_marker}"
    return prefix + filename[: max(0, 1024 - len(prefix) - len(suffix))] + suffix


async def _send_part_document(
    bot,
    target_chat_id,
    chunk_data,
    chunk_name,
    caption="",
    random_id=None,
):
    if random_id is not None:
        return await _send_part_document_mtproto(
            bot, target_chat_id, chunk_data, chunk_name, caption, random_id
        )

    token = getattr(bot, "_nebula_bot_token", None)
    if not isinstance(token, str) or not token:
        return await bot.send_document(
            chat_id=target_chat_id,
            document=io.BytesIO(chunk_data),
            file_name=chunk_name,
            force_document=True,
            caption=caption,
        )

    return await send_document_bot_api(
        bot,
        target_chat_id,
        chunk_data,
        chunk_name,
        caption,
    )


async def _send_part_document_mtproto(bot, target_chat_id, chunk_data, chunk_name, caption, random_id):
    document = io.BytesIO(chunk_data)
    document.name = chunk_name
    uploaded = await bot.save_file(document)
    media = raw.types.InputMediaUploadedDocument(
        file=uploaded,
        mime_type=bot.guess_mime_type(chunk_name) or "application/octet-stream",
        force_file=True,
        attributes=[raw.types.DocumentAttributeFilename(file_name=chunk_name)],
    )
    request = raw.functions.messages.SendMedia(
        peer=await bot.resolve_peer(target_chat_id),
        media=media,
        message=caption,
        random_id=random_id,
    )

    # A missing-part response is recoverable, but a broken sender must not loop forever.
    max_missing_part_retries = max(1, (len(chunk_data) + (512 * 1024) - 1) // (512 * 1024))
    for retry in range(max_missing_part_retries + 1):
        try:
            response = await bot.invoke(request)
            break
        except FilePartMissing as exc:
            if retry == max_missing_part_retries:
                raise RuntimeError("Telegram continuou rejeitando partes do documento") from exc
            await bot.save_file(document, file_id=uploaded.id, file_part=exc.value)
    else:
        raise RuntimeError("Telegram não confirmou o envio do documento")

    updates = getattr(response, "updates", ())
    users = {user.id: user for user in getattr(response, "users", ())}
    chats = {chat.id: chat for chat in getattr(response, "chats", ())}
    message_id = None
    for update in updates:
        update_message = getattr(update, "message", None)
        if update_message is not None:
            message = await types.Message._parse(bot, update_message, users, chats)
            if message.document is not None:
                return message
        if getattr(update, "random_id", None) == random_id:
            message_id = getattr(update, "id", None)

    if message_id is not None:
        message = await bot.get_messages(target_chat_id, message_ids=message_id)
        if message and message.document is not None:
            return message
    raise RuntimeError("Telegram aceitou ou confirmou o envio sem retornar o documento")


async def _get_bot_account_id(bot):
    me = getattr(bot, "me", None)
    if me is None:
        me = await bot.get_me()
    account_id = getattr(me, "id", None)
    if not isinstance(account_id, int):
        raise RuntimeError("Telegram não informou a identidade da conta do bot")
    return account_id


async def reserve_part_send(
    mongo, file_doc_id, bots, target_chat_id, upload_uuid, part_num, chunk_data, chunk_name, caption,
):
    digest = hashlib.sha256(chunk_data).hexdigest()
    reservation_key = f"pending_parts.{part_num}"
    target_key = str(target_chat_id)

    for _ in range(20):
        file_doc = await mongo.files.find_one({"_id": file_doc_id})
        if not file_doc or file_doc.get("status") != "uploading":
            raise RuntimeError("Registro do upload deixou de pertencer ao worker")

        reservations = file_doc.get("pending_parts") or {}
        reservation = reservations.get(str(part_num))
        if reservation:
            matches = (
                reservation.get("upload_uuid") == upload_uuid
                and reservation.get("sha256") == digest
                and reservation.get("file_size") == len(chunk_data)
                and reservation.get("chunk_name") == chunk_name
                and reservation.get("caption") == caption
                and reservation.get("target_chat_id") == target_key
            )
            if not matches:
                await mongo.files.update_one(
                    {"_id": file_doc_id, "status": "uploading"},
                    {"$set": {
                        "status": "failed",
                        "recovery_blocked": True,
                        "failed_at": int(time.time()),
                        "failed_reason": "telegram_part_reservation_mismatch",
                    }},
                )
                raise RuntimeError("Origem ou destino mudou após reservar a parte Telegram; recuperação bloqueada")
            for index, bot in enumerate(bots):
                if await _get_bot_account_id(bot) == reservation.get("bot_id"):
                    return reservation, index
            raise RuntimeError("Bot original da parte reservada não está configurado; origem preservada")

        if not bots:
            raise RuntimeError("Nenhum bot Telegram disponível para a parte reservada")
        bot_index = next_upload_bot_index(len(bots))
        bot = bots[bot_index]
        reservation = {
            "upload_uuid": upload_uuid,
            "random_id": secrets.randbits(63) or 1,
            "bot_id": await _get_bot_account_id(bot),
            "bot_name": getattr(bot, "name", None),
            "sha256": digest,
            "file_size": len(chunk_data),
            "chunk_name": chunk_name,
            "caption": caption,
            "target_chat_id": target_key,
        }
        result = await mongo.files.update_one(
            {
                "_id": file_doc_id,
                "status": "uploading",
                reservation_key: {"$exists": False},
            },
            {"$set": {reservation_key: reservation}},
        )
        if result.matched_count:
            return reservation, bot_index

    raise RuntimeError("Não foi possível reservar a parte Telegram após conflitos concorrentes")


async def _send_part_on_idle_bot(
    bot,
    target_chat_id,
    chunk_data,
    chunk_name,
    caption="",
    random_id=None,
):
    """Wait for capacity, reserve the bot, and release it before retries/backoff."""
    async with get_upload_semaphore():
        await _wait_for_streaming(bot)
        active_uploads = getattr(bot, "_nebula_uploads", 0)
        if not isinstance(active_uploads, int):
            active_uploads = 0
        bot._nebula_uploads = active_uploads + 1
        try:
            send_options = {"caption": caption}
            if random_id is not None:
                send_options["random_id"] = random_id
            return await _send_part_document(
                bot,
                target_chat_id,
                chunk_data,
                chunk_name,
                **send_options,
            )
        finally:
            active_uploads = getattr(bot, "_nebula_uploads", 1)
            if not isinstance(active_uploads, int):
                active_uploads = 1
            bot._nebula_uploads = max(0, active_uploads - 1)


# Portas Passivas
PASSIVE_PORTS = None
PASSIVE_PORTS_ERROR = None
pp_str = environ.get("PASSIVE_PORTS")
if pp_str and "-" in pp_str:
    try:
        start_p, end_p = map(int, pp_str.split("-"))
        if start_p > end_p or start_p < 1 or end_p > 65535:
            raise ValueError(f"invalid passive port range: {pp_str}")
        PASSIVE_PORTS = range(start_p, end_p + 1)
    except (ValueError, TypeError) as exc:
        PASSIVE_PORTS_ERROR = str(exc)

# TLS / FTPS (RFC 4217)
TLS_CERTFILE = environ.get("TLS_CERTFILE")
TLS_KEYFILE = environ.get("TLS_KEYFILE")
TLS_REQUIRE_CLIENT_CERT = environ.get("TLS_REQUIRE_CLIENT_CERT", "false").lower() in ("1", "true", "yes")
TLS_REQUIRED = environ.get("TLS_REQUIRED", "false").lower() in ("1", "true", "yes")
FTP_SECURITY_MODE = environ.get("FTP_SECURITY_MODE") or (
    "ftps-explicit" if TLS_CERTFILE and TLS_KEYFILE else "ftp"
)
CONTROL_ENABLED = environ.get("CONTROL_ENABLED", "false").lower() in ("1", "true", "yes")
CONTROL_HOST = environ.get("CONTROL_HOST", "127.0.0.1")
CONTROL_PORT = int(environ.get("CONTROL_PORT", "2130"))
CONTROL_DRAIN_TIMEOUT = max(1, int(environ.get("CONTROL_DRAIN_TIMEOUT", "300")))
PRUNE_PREVIEW_TTL = max(30, int(environ.get("PRUNE_PREVIEW_TTL", "300")))


def configured_paths(name, fallback=""):
    return tuple(
        Path(path.strip()).expanduser().resolve()
        for path in environ.get(name, fallback).split(";")
        if path.strip()
    )


FEED_ALLOWED_ROOTS = configured_paths("FEED_ALLOWED_ROOTS")
FEED_ALLOWED_DESTINATIONS = configured_paths("FEED_ALLOWED_DESTINATIONS")
STRM_OUTPUT_ROOTS = configured_paths(
    "STRM_OUTPUT_ROOTS",
    environ.get("STRM_OUTPUT_DIR", str(Path(__file__).resolve().parent / "strm_library")),
)
FEED_STATE_DIR = Path(
    environ.get("FEED_STATE_DIR", str(Path(__file__).resolve().parent / ".nebula_state"))
).resolve()
FEED_STOP_TIMEOUT = max(1, int(environ.get("FEED_STOP_TIMEOUT", "15")))

# --- CONTROLE DE LOCKS (PROTEÇÃO) ---
ACTIVE_UPLOADS = set()


def is_staging_path(path):
    try:
        target = os.path.abspath(path)
    except (TypeError, ValueError):
        return False
    for root in STAGING_DIRS:
        try:
            if os.path.commonpath([root, target]) == root:
                return True
        except ValueError:
            continue
    return False


MEDIA_EXTENSIONS = {
    ".mkv", ".mp4", ".avi", ".mov", ".wmv", ".m4v",
    ".sub", ".ass", ".ssa", ".vtt", ".strm",
}


def _make_owner_writable(path: str):
    mode = os.lstat(path).st_mode
    if stat.S_ISLNK(mode):
        raise PermissionError(f"Refusing to change permissions on symlink: {path}")
    if os.name == "nt":
        os.chmod(path, stat.S_IWRITE)
        return
    if os.chmod not in os.supports_follow_symlinks:
        raise OSError("Safe permission update without following symlinks is unavailable")
    permissions = stat.S_IMODE(mode) | stat.S_IWUSR
    if stat.S_ISDIR(mode):
        permissions |= stat.S_IRUSR | stat.S_IXUSR
    os.chmod(path, permissions, follow_symlinks=False)


def _cleanup_empty_parent_dirs(parent_dir: str):
    """Remove parent directories if no media files remain inside them."""
    current = os.path.abspath(parent_dir)
    while current and os.path.exists(current):
        parent_up = os.path.dirname(current)
        if parent_up == current:
            break

        has_media = False
        try:
            for _root, _, files in os.walk(current):
                if any(os.path.splitext(f)[1].lower() in MEDIA_EXTENSIONS for f in files):
                    has_media = True
                    break
        except Exception:
            break

        if has_media:
            break

        folder_name = os.path.basename(current).lower()
        if folder_name in ("filmes", "series", "midias"):
            if not os.listdir(current):
                try:
                    os.rmdir(current)
                    logger.info("Removida pasta vazia: %s", current)
                except OSError:
                    pass
            break

        try:
            def _onerror(func, p, _):
                with contextlib.suppress(Exception):
                    _make_owner_writable(p)
                    func(p)
            shutil.rmtree(current, onerror=_onerror)
            if not os.path.exists(current):
                logger.info("Removida pasta sem midias: %s", current)
            else:
                break
        except OSError as exc:
            logger.debug("Falha ao remover pasta %s: %s", current, exc)
            break
        current = parent_up


def safe_remove_staging_file(path, force_delete=False):
    try:
        target = os.path.abspath(path)
        in_staging = is_staging_path(target)

        if not in_staging and not force_delete:
            logger.debug("source cleanup skipped outside staging: %s", path)
            return
        try:
            os.remove(target)
        except PermissionError:
            _make_owner_writable(target)
            os.remove(target)
        logger.info("Removido arquivo: %s", target)
        _cleanup_empty_parent_dirs(os.path.dirname(target))
    except OSError as exc:
        logger.debug("staging cleanup skipped: %s", exc)


def queue_identity_candidates(path: str) -> list[str]:
    """Inclui a chave atual e a forma em minúsculas gravada por versões antigas no Windows."""
    identity = queue_identity(path)
    return [identity, identity.lower()] if os.name == "nt" else [identity]


def _search_key(value):
    return (value or "").strip().casefold()


STAGING_SAFE_NAME_RE = re.compile(r"^[0-9a-f]{32}_.+")


class SafeStreamHandler(logging.StreamHandler):
    def emit(self, record):
        try:
            msg = self.format(record)
            encoding = getattr(self.stream, "encoding", None) or "utf-8"
            msg = msg.encode(encoding, errors="replace").decode(encoding, errors="replace")
            self.stream.write(msg + self.terminator)
            self.flush()
        except Exception:
            self.handleError(record)


class CompactingFileHandler(RotatingFileHandler):
    def __init__(self, filename, compact_lines, context_file, **kwargs):
        super().__init__(filename, **kwargs)
        self.compact_lines = max(int(compact_lines), 1)
        self.context_file = context_file
        self.line_count = 0
        self.recent_lines = deque(maxlen=self.compact_lines)
        self.compaction_disabled = False

    def emit(self, record):
        super().emit(record)
        if self.compaction_disabled:
            return
        self.line_count += 1
        self.recent_lines.append(self.format(record))
        if self.line_count >= self.compact_lines:
            self.compact_context()

    def compact_context(self):
        lines = list(self.recent_lines)
        if not lines:
            return
        now = time.strftime("%Y-%m-%d %H:%M:%S")
        completed = sum("Concluido:" in line for line in lines)
        failed = sum(("falhou" in line.lower()) or ("erro" in line.lower()) or ("Traceback" in line) for line in lines)
        queue_lines = [line for line in lines if "Fila:" in line]
        progress_lines = [line for line in lines if "Progresso:" in line]
        tail = lines[-20:]
        summary = [
            f"## Compactacao {now}",
            "",
            f"- linhas compactadas: {len(lines)}",
            f"- concluidos no trecho: {completed}",
            f"- linhas com erro/falha no trecho: {failed}",
        ]
        if queue_lines:
            summary.append(f"- ultimo estado de fila: {queue_lines[-1]}")
        if progress_lines:
            summary.append(f"- ultimo progresso: {progress_lines[-1]}")
        summary.extend(["", "### Ultimas 20 linhas antes da limpeza", "```text", *tail, "```", ""])
        try:
            with open(self.context_file, "a", encoding="utf-8", errors="replace") as fh:
                fh.write("\n".join(summary))
        except Exception:
            self.compaction_disabled = True
            return
        if self.stream:
            try:
                self.stream.flush()
                self.stream.seek(0)
                self.stream.truncate()
            except Exception:
                pass
        self.line_count = 0
        self.recent_lines.clear()


def _get_writable_file_path(filename: str) -> str:
    try:
        p = Path(filename)
        if p.is_absolute():
            p.parent.mkdir(parents=True, exist_ok=True)
            with open(p, "a", encoding="utf-8") as f:
                pass
            return str(p)
        with open(filename, "a", encoding="utf-8") as f:
            pass
        return filename
    except Exception:
        pass

    for base in [
        os.environ.get("PROGRAMDATA"),
        os.environ.get("LOCALAPPDATA"),
        os.environ.get("APPDATA"),
        os.environ.get("TEMP"),
    ]:
        if not base:
            continue
        try:
            target_dir = Path(base) / "Mulletaflix" / "nebula"
            target_dir.mkdir(parents=True, exist_ok=True)
            target_path = target_dir / Path(filename).name
            with open(target_path, "a", encoding="utf-8") as f:
                pass
            return str(target_path)
        except Exception:
            continue
    return filename


# --- LOGGING ---
log_formatter = SingleLineFormatter('%(asctime)s - %(levelname)s - %(message)s')
console_handler = SafeStreamHandler()
console_handler.setFormatter(log_formatter)
logger = logging.getLogger("NebulaFTP")
logger.setLevel(getattr(logging, LOG_LEVEL.upper(), logging.INFO))
logger.addHandler(console_handler)

try:
    log_target = _get_writable_file_path(environ.get("LOG_FILE", "nebula.log"))
    context_target = _get_writable_file_path(LOG_CONTEXT_FILE)
    log_handler = CompactingFileHandler(
        log_target,
        compact_lines=LOG_COMPACT_LINES,
        context_file=context_target,
        maxBytes=LOG_MAX_SIZE*1024*1024,
        backupCount=LOG_BACKUP_COUNT,
        encoding="utf-8",
        errors="replace",
    )
    log_handler.setFormatter(log_formatter)
    logger.addHandler(log_handler)
except Exception as log_err:
    logger.warning("Log em arquivo desabilitado devido a permissoes: %s", log_err)


# --- MÉTRICAS ---
class Metrics:
    uploads_total = 0; uploads_failed = 0; bytes_uploaded = 0
    @classmethod
    def log_success(cls, size): cls.uploads_total += 1; cls.bytes_uploaded += size
    @classmethod
    def log_fail(cls): cls.uploads_failed += 1
    @classmethod
    def report(cls):
        mb = cls.bytes_uploaded / (1024*1024)
        logger.debug(f"Stats runtime: enviados={cls.uploads_total} volume={mb:.2f} MB falhas={cls.uploads_failed}")


async def log_queue_state(mongo, event):
    try:
        counts = {"queued": 0, "staging": 0, "uploading": 0, "retry_wait": 0, "completed": 0, "failed": 0}
        async for row in mongo.files.aggregate([
            {"$match": {"type": "file"}},
            {"$group": {"_id": "$status", "count": {"$sum": 1}}},
        ]):
            if row["_id"] in counts:
                counts[row["_id"]] = row["count"]
        queued = counts["queued"]
        staging = counts["staging"]
        uploading = counts["uploading"]
        retry_wait = counts["retry_wait"]
        completed = counts["completed"]
        failed = counts["failed"]
        pending = queued + staging + uploading

        # Lê estatísticas de pendentes físicos do disco do alimentador
        pending_disk = 0
        try:
            feeder_stats = await mongo.stats.find_one({"_id": "feeder"})
            if feeder_stats:
                pending_disk = feeder_stats.get("pending_disk_files", 0)
        except Exception:
            pass

        log_fn = logger.info
        if event == "intervalo":
            log_fn = logger.debug
        elif event.startswith(("enfileirado:", "reenfileirado:")):
            log_fn = logger.debug
        log_fn(
            "Fila: evento=%s stage=%s fila=%s enviando=%s retry_wait=%s enviados=%s falhas=%s faltam=%s (no disco=%s)",
            event, staging, queued, uploading, retry_wait, completed, failed, pending, pending_disk
        )
    except Exception as exc:
        logger.warning("Fila: falha ao calcular status: %s", exc)


EPISODE_RE = re.compile(r"(?i)(?P<prefix>.*?)(?:[.\s_-]+)?s(?P<season>\d{1,2})e(?P<episode>\d{1,3})")


def series_parent_from_filename(user_root, filename):
    stem = os.path.splitext(filename)[0]
    match = EPISODE_RE.search(stem)
    if not match:
        return None
    series_name = match.group("prefix").strip(" ._-")
    if not series_name:
        return None
    series_name = re.sub(r"[._]+", " ", series_name)
    series_name = re.sub(r"\s+", " ", series_name).strip()
    season = int(match.group("season"))
    return f"{user_root}/Series/{series_name}/Season {season:02d}"


async def resolve_parent_to_path(mongo, parent, default_user_root: str) -> str:
    """Safely converts parent (whether string, ObjectId, None, etc.) to a valid string path."""
    if isinstance(parent, str):
        p = parent.strip()
        if not p or p == "/":
            return default_user_root
        return "/" + p.strip("/")
    if parent is None:
        return f"{default_user_root}/Filmes"

    curr = parent
    path_parts = []
    visited = set()
    try:
        while curr and curr not in visited:
            visited.add(curr)
            if isinstance(curr, str):
                path_parts.insert(0, curr.strip("/"))
                break
            parent_doc = await mongo.files.find_one({"_id": curr})
            if not parent_doc:
                break
            name = parent_doc.get("name")
            if name:
                path_parts.insert(0, name)
            curr = parent_doc.get("parent")
    except Exception as e:
        logger.warning("Erro ao resolver parent ObjectId %s: %s", parent, e)

    if path_parts:
        full = "/" + "/".join(filter(None, path_parts))
        if not full.startswith(default_user_root):
            full = f"{default_user_root}{full}"
        return full
    return f"{default_user_root}/Filmes"


async def resolve_media_parent(mongo, parent, filename):
    default_user_root = f"/{environ.get('NEBULA_LIBRARY_USER', 'raphael')}"
    if not isinstance(parent, str):
        parent = await resolve_parent_to_path(mongo, parent, default_user_root)

    stem = os.path.splitext(filename)[0]
    if not is_uploadable_name(filename):
        return parent

    parts = parent.strip("/").split("/")
    user_root = f"/{parts[0]}" if parts and parts[0] else default_user_root
    category = library_category(parent)
    # These roots are authoritative too.  In particular, episodic content
    # under Animações/Doramas/Novelas must stay in that category instead of
    # being silently rerouted to /Series.
    if category in LIBRARY_CATEGORIES - {"filmes"}:
        return parent

    series_parent = series_parent_from_filename(user_root, filename)
    if series_parent:
        if series_parent != parent:
            logger.info("Roteando episodio para pasta da serie: %s -> %s", filename, series_parent)
        return series_parent

    films_root = f"{user_root}/Filmes"
    if parent.startswith(f"{films_root}/"):
        return parent

    exact_candidates = await mongo.files.find({
        "type": "dir",
        "name": stem,
        "parent": {"$regex": f"^{re.escape(films_root)}(/|$)"},
    }).to_list(length=20)
    if exact_candidates:
        exact_candidates.sort(key=lambda doc: (doc["parent"].count("/")))
        routed = f"{exact_candidates[0]['parent']}/{stem}"
        if routed != parent:
            logger.info("Roteando vídeo para pasta do filme: %s -> %s", filename, routed)
        return routed

    movie_dirs = await mongo.files.find({"type": "dir", "parent": films_root}).to_list(length=5000)
    best = max(movie_dirs, key=lambda doc: movie_folder_score(filename, doc["name"]), default=None)
    if best and movie_folder_score(filename, best["name"]) >= 0.60:
        routed = f"{films_root}/{best['name']}"
        if routed != parent:
            logger.info("Roteando vídeo para pasta do filme: %s -> %s", filename, routed)
        return routed

    now = int(time.time())
    await mongo.files.update_one(
        {"name": "Filmes", "parent": user_root},
        {"$setOnInsert": {"type": "dir", "ctime": now, "mtime": now, "size": 0}},
        upsert=True,
    )
    await mongo.files.update_one(
        {"name": stem, "parent": films_root},
        {"$setOnInsert": {"type": "dir", "ctime": now, "mtime": now, "size": 0}},
        upsert=True,
    )
    routed = f"{films_root}/{stem}"
    logger.info("Roteando vídeo para nova pasta do filme: %s -> %s", filename, routed)
    return routed


async def stats_reporter(mongo):
    while True:
        try:
            for staging_dir in STAGING_DIRS:
                if not os.path.exists(staging_dir):
                    continue
                for root, dirs, files in os.walk(staging_dir):
                    if os.path.normcase(root) == os.path.normcase(staging_dir):
                        dirs[:] = [name for name in dirs if name.lower() != "strm"]
                    for f in files:
                        if f.endswith(".partial"):
                            continue
                        if not is_uploadable_name(f):
                            continue
                        fp = os.path.join(root, f)

                        # Ignora se já estiver sendo enviado (evita duplicar na fila)
                        if fp in ACTIVE_UPLOADS:
                            continue

                        existing_by_path = await mongo.files.find_one({
                            "local_path": fp,
                            "type": "file"
                        })
                        if existing_by_path and existing_by_path.get("recovery_blocked"):
                            continue
                        if existing_by_path and existing_by_path.get("status") in {"queued", "uploading", "completed", "staging"}:
                            continue

                        try:
                            size_t1 = os.path.getsize(fp)
                        except FileNotFoundError:
                            continue
                        if size_t1 == 0:
                            continue

                        display_name = f
                        if root == staging_dir and STAGING_SAFE_NAME_RE.match(f):
                            display_name = f[33:]

                        rel_dir = os.path.relpath(root, staging_dir)

                        if rel_dir == ".":
                            parent_path = "/"
                        else:
                            normalized_rel = rel_dir.replace(os.sep, "/")
                            parent_path = f"/{normalized_rel}"

                        parent_path = await resolve_media_parent(mongo, parent_path, display_name)

                        existing_active = await mongo.files.find_one({
                            "name": display_name,
                            "parent": parent_path,
                            "status": {"$in": ["queued", "uploading", "completed", "staging"]}
                        })
                        if existing_active:
                            if existing_active.get("status") == "completed":
                                safe_remove_staging_file(fp, force_delete=True)
                            continue

                        doc = await mongo.files.find_one({"name": display_name, "parent": parent_path})
                        if not doc and existing_by_path and existing_by_path.get("status") in {"failed", "staging", "retry_wait"}:
                            doc = existing_by_path
                        if doc and doc.get("recovery_blocked"):
                            continue
                        if doc and doc.get("status") in {"queued", "uploading", "completed", "staging"}:
                            continue

                        if doc and doc.get("status") in {"failed", "staging", "retry_wait"}:
                            await mongo.files.update_one(
                                {"_id": doc["_id"]},
                                {"$set": {"name": display_name, "parent": parent_path, "status": "queued", "local_path": fp, "queue_identity": queue_identity(fp), "size": size_t1}}
                            )
                            task = {
                                "path": fp, "filename": display_name, "parent": parent_path, "size": size_t1
                            }
                            if not await enqueue_upload_if_available(task):
                                logger.info("Arquivo preservado na fila; aguardando bot Telegram ativo: %s", display_name)
                            logger.debug(f"Reenfileirado: {display_name}")
                            await log_queue_state(mongo, f"reenfileirado:{display_name}")
                        elif not doc:
                            await asyncio.sleep(2)
                            try:
                                if os.path.getsize(fp) != size_t1:
                                    continue
                            except FileNotFoundError:
                                continue

                            logger.debug(f"Detectado: {display_name} -> {parent_path}")

                            if parent_path != "/":
                                parts = parent_path.strip("/").split("/")
                                current_parent = "/"
                                for part in parts:
                                    await mongo.files.update_one(
                                        {"name": part, "parent": current_parent},
                                        {"$setOnInsert": {"type": "dir", "ctime": int(time.time()), "mtime": int(time.time()), "size": 0}},
                                        upsert=True
                                    )
                                    if current_parent == "/":
                                        current_parent = "/" + part
                                    else:
                                        current_parent = f"{current_parent}/{part}"

                            file_doc = {
                                "type": "file", "name": display_name, "parent": parent_path, "size": size_t1,
                                "status": "queued", "local_path": fp, "queue_identity": queue_identity(fp),
                                "mtime": int(time.time()), "ctime": int(time.time()), "parts": [],
                                "search_name": _search_key(display_name), "search_parent": _search_key(parent_path)
                            }

                            try:
                                queue_identities = queue_identity_candidates(fp)
                                file_doc["queue_identity"] = queue_identities[0]
                                result = await mongo.files.update_one(
                                    {"queue_identity": {"$in": queue_identities}},
                                    {"$setOnInsert": file_doc},
                                    upsert=True,
                                )
                                if not result.upserted_id:
                                    logger.debug("Já enfileirado por outro produtor: %s", display_name)
                                    continue
                                task = {
                                    "path": fp, "filename": display_name, "parent": parent_path, "size": size_t1
                                }
                                if not await enqueue_upload_if_available(task):
                                    logger.info("Arquivo registrado na fila; aguardando bot Telegram ativo: %s", display_name)
                                logger.debug(f"Enfileirado: {display_name}")
                                await log_queue_state(mongo, f"enfileirado:{display_name}")
                            except Exception as e:
                                logger.warning(f"Erro registro {display_name}: {e}")

        except Exception as e:
            logger.error(f"? Erro Watcher: {e}")

        await asyncio.sleep(5)



async def cleanup_strm_duplicate_records(mongo):
    pattern = re.compile(r"^[0-9a-f]{24}\.[^.]+$", re.IGNORECASE)
    removed = 0
    async for doc in mongo.files.find(
        {
            "type": "file",
            "name": {"$regex": pattern},
            "$or": [{"pending_parts": {"$exists": False}}, {"pending_parts": {}}],
        },
        {"_id": 1, "name": 1, "local_path": 1, "size": 1},
    ):
        local_path = doc.get("local_path")
        if not local_path:
            continue
        sibling = None
        async for candidate in mongo.files.find(
            {
                "_id": {"$ne": doc["_id"]},
                "type": "file",
                "size": doc.get("size"),
                "name": {"$not": pattern},
            },
            {"_id": 1, "local_path": 1},
        ):
            candidate_path = candidate.get("local_path")
            if candidate_path and os.path.basename(candidate_path) == os.path.basename(local_path):
                sibling = candidate
                break
        if sibling:
            await mongo.files.delete_one({"_id": doc["_id"]})
            removed += 1
    if removed:
        logger.warning("Removidos %s registros temporarios STRM duplicados.", removed)


async def cleanup_duplicate_target_records(mongo):
    """Preserva registros duplicados legados para permitir recuperação do stage.

    Registros duplicados não devem apagar arquivos automaticamente: em uma fila
    compartilhada, outra instância pode ainda estar usando o mesmo arquivo.
    """
    removed = 0
    async for doc in mongo.files.find(
        {"status": "failed", "failed_reason": "duplicate_target"},
        {"_id": 1, "name": 1, "local_path": 1, "parent": 1},
    ):
        await mongo.files.update_one(
            {"_id": doc["_id"]},
            {"$set": {"failed_reason": "duplicate_target_preserved", "preserved_at": int(time.time())}},
        )
        removed += 1
    if removed:
        logger.warning("Preservados %s registros duplicados legados; nenhum arquivo foi removido do stage.", removed)


def extract_media_year(name: str, parent_name: str = "") -> int:
    """Extrai o ano da midia (1900-2099) a partir do nome do arquivo e/ou pasta."""
    for text in (name, parent_name):
        if not text:
            continue
        bracket_matches = re.findall(r"[\(\[]\s*((?:19|20)\d{2})\s*[\)\]]", text)
        if bracket_matches:
            return int(bracket_matches[-1])
        delim_matches = re.findall(r"(?:^|[.\s_\-\(\[])((?:19|20)\d{2})(?:$|[.\s_\-\)\]])", text)
        if delim_matches:
            return int(delim_matches[-1])
        word_matches = re.findall(r"\b((?:19|20)\d{2})\b", text)
        if word_matches:
            return int(word_matches[-1])
    return 0


def get_media_category_priority(parent: str, filename: str) -> int:
    """Retorna a prioridade da categoria: Filmes (0), Porno (1), Series (2), Outros (3)."""
    p_lower = (parent or "").lower()
    f_lower = (filename or "").lower()
    if any(x in p_lower for x in ["/filmes", "filmes", "filme", "movie", "movies"]):
        return 0
    if any(x in p_lower for x in ["/porno", "porno", "porn", "xxx", "hentai", "adulto"]) or re.search(r"\b(porno|porn|xxx|hentai|adulto)\b", f_lower):
        return 1
    if any(x in p_lower for x in ["/series", "series", "serie"]) or re.search(r"(?i)\bS\d{1,2}[ ._-]*E\d{1,3}\b|\b\d{1,2}x\d{1,3}\b|season", f_lower):
        return 2
    return 3


def doc_download_timestamp(doc):
    mt = doc.get("mtime") or doc.get("ctime")
    if mt:
        return mt
    lp = doc.get("local_path")
    if lp and os.path.exists(lp):
        try:
            return os.path.getmtime(lp)
        except OSError:
            pass
    return 0


async def resolve_local_path(mongo, doc):
    """Verifica se o local_path existe; se nao existir, tenta localiza-lo em qualquer STAGING_DIRS configurado."""
    local_path = doc.get("local_path")
    if local_path and os.path.exists(local_path):
        return local_path

    filename = doc.get("name") or (os.path.basename(local_path) if local_path else None)
    if not filename:
        return None

    for stage_root in STAGING_DIRS:
        candidates = [
            os.path.join(stage_root, filename),
            os.path.join(stage_root, "strm", filename),
        ]
        if local_path:
            try:
                rel = os.path.splitdrive(local_path)[1].lstrip("\\/")
                for prefix in ("NebulaStage", "staging"):
                    if rel.lower().startswith(prefix.lower()):
                        rel = rel[len(prefix):].lstrip("\\/")
                candidates.append(os.path.join(stage_root, rel))
            except Exception:
                pass
        for cand in candidates:
            if os.path.exists(cand) and os.path.isfile(cand):
                abs_cand = os.path.abspath(cand)
                try:
                    await mongo.files.update_one({"_id": doc["_id"]}, {"$set": {"local_path": abs_cand, "queue_identity": queue_identity(abs_cand)}})
                except Exception as exc:
                    logger.warning("Não foi possível persistir o caminho recuperado da fila %s: %s", doc.get("_id"), exc)
                    return None
                doc["local_path"] = abs_cand
                doc["queue_identity"] = queue_identity(abs_cand)
                return abs_cand
    return None


async def restore_pending_uploads(mongo):
    await cleanup_duplicate_target_records(mongo)
    count = 0
    query = {
        "type": "file",
        "status": {"$in": ["queued", "uploading", "staging"]},
        "local_path": {"$exists": True},
        "recovery_blocked": {"$ne": True},
    }
    pending = [doc async for doc in mongo.files.find(query)]
    pending.sort(key=lambda doc: (
        doc_download_timestamp(doc),
        doc.get("name", "").lower(),
    ))
    for doc in pending:
        try:
            local_path = await resolve_local_path(mongo, doc)
            if not local_path or not os.path.exists(local_path):
                await mongo.files.update_one(
                    {"_id": doc["_id"]},
                    {"$set": {
                        # Do not leave interrupted/missing files marked as actively
                        # uploading: the C# automatic backup gate uses this status
                        # and would otherwise wait forever for an upload that cannot run.
                        "status": "queued",
                        "failed_at": int(time.time()),
                        "failed_reason": "local_path_missing",
                        "recovery_required": True,
                    }},
                )
                logger.warning("Fila restaurada preservou registro sem arquivo local: %s (disco/stage ausente)", doc.get("name"))
                continue
            parent = await resolve_media_parent(mongo, doc.get("parent"), doc["name"])
            duplicate = await mongo.files.find_one(
                {"_id": {"$ne": doc["_id"]}, "parent": parent, "name": doc["name"]},
                {"_id": 1},
            )
            if duplicate:
                await mongo.files.update_one(
                    {"_id": doc["_id"]},
                    {"$set": {"status": "queued", "failed_reason": "duplicate_target_preserved", "recovery_required": True}},
                )
                logger.warning("Fila restaurada preservou duplicado no local e na fila: %s em %s", doc["name"], parent)
                continue
            try:
                await mongo.files.update_one(
                    {"_id": doc["_id"]},
                    {
                        "$set": {"status": "staging", "parent": parent},
                        "$unset": {"scanner_claim_id": "", "scanner_claimed_at": "", "scanner_enqueued": "", "scanner_retry_after": ""},
                    },
                )
            except DuplicateKeyError:
                await mongo.files.update_one(
                    {"_id": doc["_id"]},
                    {"$set": {"status": "queued", "failed_reason": "duplicate_target_preserved", "recovery_required": True}},
                )
                logger.warning("Fila restaurada encontrou duplicado concorrente e preservou local/fila: %s em %s", doc["name"], parent)
                continue
            await UPLOAD_QUEUE.put({
                "path": local_path,
                "filename": doc["name"],
                "parent": parent,
                "size": doc.get("size", os.path.getsize(local_path)),
            })
            count += 1
        except Exception as exc:
            logger.error("Erro ao restaurar arquivo pendente %s: %s", doc.get("name"), exc)
    logger.info("Fila restaurada: %s arquivo(s) pendente(s)", count)
    await log_queue_state(mongo, "restauracao")


async def queued_mongo_scanner(mongo, max_workers=None):
    """Scans MongoDB for 'queued' files with local_path in oldest-downloaded-first order (mtime/ctime ascending) and moves them to UPLOAD_QUEUE."""
    if max_workers is None:
        max_workers = min(MAX_WORKERS, UPLOAD_CONCURRENCY)
    batch_limit = max(max_workers, 30)
    logger.info("Iniciando queued_mongo_scanner ordenado pelo arquivo mais antigo baixado (intervalo=1s, max_por_iteracao=%d)", batch_limit)
    scanner_id = uuid.uuid4().hex
    staging_recovery_ids = {}
    enqueued_claim_ids = {}

    while True:
        try:
            now = int(time.time())
            for file_id, retry_at in tuple(enqueued_claim_ids.items()):
                if retry_at > now:
                    continue
                try:
                    await mongo.files.update_one(
                        {"_id": file_id, "status": "staging", "scanner_claim_id": scanner_id},
                        {"$set": {
                            "status": "queued", "scanner_enqueued": True,
                        }, "$unset": {"scanner_claim_id": "", "scanner_claimed_at": "", "scanner_retry_after": ""}},
                    )
                    enqueued_claim_ids.pop(file_id, None)
                except Exception as retry_exc:
                    enqueued_claim_ids[file_id] = now + 5
                    logger.warning("Scanner Mongo: confirmação da fila aguardando banco (%s): %s", file_id, retry_exc)

            stale_claims = mongo.files.find(
                {
                    "type": "file",
                    "status": "staging",
                    "scanner_claim_id": {"$exists": True},
                    "scanner_claimed_at": {"$lte": now - 5},
                    "scanner_enqueued": {"$ne": True},
                },
                {"_id": 1},
            )
            async for stale in stale_claims:
                file_id = stale["_id"]
                retry_at = staging_recovery_ids.get(file_id, 0)
                if retry_at > now or file_id in enqueued_claim_ids:
                    continue
                try:
                    await mongo.files.update_one(
                        {"_id": file_id, "status": "staging", "scanner_claim_id": stale.get("scanner_claim_id")},
                        {"$set": {
                            "status": "queued",
                            "failed_at": now,
                            "failed_reason": "queue_scanner_transient_error",
                            "scanner_retry_after": now + 5,
                        }, "$unset": {"scanner_claim_id": "", "scanner_claimed_at": "", "scanner_enqueued": ""}},
                    )
                    staging_recovery_ids.pop(file_id, None)
                except Exception as retry_exc:
                    staging_recovery_ids[file_id] = now + 5
                    logger.warning("Scanner Mongo: retry de recuperação staging aguardando banco (%s): %s", file_id, retry_exc)

            found = 0

            for _ in range(batch_limit):
                # If large lane is running low, prioritize pulling large files so large workers never starve
                large_needed = hasattr(UPLOAD_QUEUE, "large_qsize") and UPLOAD_QUEUE.large_qsize() < 6
                # Registros cujo stage sumiu ficam preservados para recuperação,
                # mas não devem ser revendidos em loop a cada segundo.
                q = {
                    "type": "file",
                    "status": "queued",
                    "local_path": {"$exists": True},
                    "recovery_required": {"$ne": True},
                    "recovery_blocked": {"$ne": True},
                    "scanner_enqueued": {"$ne": True},
                    "$or": [
                        {"scanner_retry_after": {"$exists": False}},
                        {"scanner_retry_after": {"$lte": int(time.time())}},
                    ],
                }
                doc = None
                if large_needed:
                    q_large = dict(q)
                    q_large["size"] = {"$gt": SMALL_FILE_MAX_BYTES}
                    doc = await mongo.files.find_one_and_update(
                        q_large,
                        {
                            "$set": {
                                "status": "staging",
                                "staged_at": int(time.time()),
                                "scanner_claim_id": scanner_id,
                                "scanner_claimed_at": int(time.time()),
                                "scanner_enqueued": False,
                            },
                            "$unset": {"scanner_retry_after": ""},
                        },
                        sort=[("mtime", 1), ("ctime", 1), ("_id", 1)],
                    )
                    if not doc:
                        large_needed = False

                if not doc:
                    doc = await mongo.files.find_one_and_update(
                        q,
                        {
                            "$set": {
                                "status": "staging",
                                "staged_at": int(time.time()),
                                "scanner_claim_id": scanner_id,
                                "scanner_claimed_at": int(time.time()),
                                "scanner_enqueued": False,
                            },
                            "$unset": {"scanner_retry_after": ""},
                        },
                        sort=[("mtime", 1), ("ctime", 1), ("_id", 1)],
                    )
                if not doc:
                    break
                try:
                    local_path = await resolve_local_path(mongo, doc)
                    if not local_path or not os.path.exists(local_path):
                        await mongo.files.update_one(
                            {"_id": doc["_id"]},
                            {"$set": {
                                "status": "queued",
                                "failed_at": int(time.time()),
                                "failed_reason": "local_path_missing",
                                "recovery_required": True,
                            }},
                        )
                        logger.warning("Scanner Mongo: preservado arquivo sem local_path válido para recuperação: %s", doc.get("name"))
                        continue
                    parent = await resolve_media_parent(mongo, doc.get("parent"), doc["name"])
                    duplicate = await mongo.files.find_one(
                        {"_id": {"$ne": doc["_id"]}, "parent": parent, "name": doc["name"]},
                        {"_id": 1},
                    )
                    if duplicate:
                        await mongo.files.update_one(
                            {"_id": doc["_id"]},
                            {"$set": {"status": "queued", "failed_reason": "duplicate_target_preserved", "recovery_required": True}},
                        )
                        logger.warning("Scanner Mongo: preservou duplicado do local e da fila: %s em %s", doc["name"], parent)
                        continue
                    try:
                        await mongo.files.update_one({"_id": doc["_id"]}, {"$set": {"parent": parent}})
                    except DuplicateKeyError:
                        await mongo.files.update_one(
                            {"_id": doc["_id"]},
                            {"$set": {"status": "queued", "failed_reason": "duplicate_target_preserved", "recovery_required": True}},
                        )
                        logger.warning("Scanner Mongo: duplicado concorrente preservado no local e na fila: %s em %s", doc["name"], parent)
                        continue
                    await UPLOAD_QUEUE.put({
                        "path": local_path,
                        "filename": doc["name"],
                        "parent": parent,
                        "size": doc.get("size", os.path.getsize(local_path)),
                    })
                    enqueued_claim_ids[doc["_id"]] = int(time.time()) + 5
                    try:
                        await mongo.files.update_one(
                            {"_id": doc["_id"], "status": "staging", "scanner_claim_id": scanner_id},
                            {"$set": {"status": "queued", "scanner_enqueued": True},
                             "$unset": {"scanner_claim_id": "", "scanner_claimed_at": "", "scanner_retry_after": ""}},
                        )
                        enqueued_claim_ids.pop(doc["_id"], None)
                    except Exception as ack_exc:
                        logger.warning("Scanner Mongo: confirmação de item enfileirado será repetida (%s): %s", doc.get("name"), ack_exc)
                    found += 1
                    logger.info("Scanner Mongo: enfileirado para upload (mais antigo): %s (mtime=%s, local_path=%s)", doc["name"], doc.get("mtime"), local_path)
                except Exception as doc_exc:
                    logger.error("Scanner Mongo: erro processando arquivo %s: %s", doc.get("name"), doc_exc)
                    retry_at = int(time.time()) + 5
                    try:
                        await mongo.files.update_one(
                            {"_id": doc["_id"], "status": "staging", "scanner_claim_id": scanner_id},
                            {"$set": {
                                "status": "queued",
                                "failed_at": int(time.time()),
                                "failed_reason": "queue_scanner_transient_error",
                                "scanner_retry_after": retry_at,
                            }, "$unset": {"scanner_claim_id": "", "scanner_claimed_at": "", "scanner_enqueued": ""}},
                        )
                    except Exception as retry_exc:
                        staging_recovery_ids[doc["_id"]] = int(time.time()) + 5
                        logger.warning("Scanner Mongo: não conseguiu liberar item staging para retry (%s): %s", doc.get("name"), retry_exc)
            if found:
                logger.info("Scanner Mongo: %s arquivo(s) movidos para fila de upload (max_por_iteracao=%d)", found, max_workers)
            else:
                logger.debug("Scanner Mongo: nenhum arquivo 'queued' com local_path encontrado")
        except Exception as exc:
            logger.warning("Scanner Mongo aguardando: %s", exc)
        await asyncio.sleep(1)


async def staging_scanner(mongo, staging_dirs):
    """Monitora pastas de stage (STAGING_DIRS) e registra arquivos pendentes/orfãos no MongoDB."""
    logger.info("Iniciando scanner de pastas de stage: %s", staging_dirs)
    while True:
        try:
            for stage_root in staging_dirs:
                stage_path = Path(stage_root)
                if not stage_path.exists():
                    continue
                # Busca todos os formatos aceitos pelo pipeline.  Manter uma
                # lista separada de extensoes de video fazia imagens, audios
                # e legendas enviadas ao Telegram desaparecerem da arvore.
                for file_path in stage_path.rglob("*"):
                    if file_path.is_file() and is_uploadable_name(file_path.name):
                        # Ignora arquivos temporarios ou de download parcial
                        name_str = file_path.name
                        if name_str.startswith(".") or ".part" in name_str.lower() or name_str.endswith(".download"):
                            continue
                        try:
                            size = file_path.stat().st_size
                            if size == 0:
                                continue
                            file_stat = file_path.stat()
                            file_mtime = int(file_stat.st_mtime)
                            file_ctime = int(file_stat.st_ctime)

                            # Inferir nome da midia
                            inferred_name = file_path.name
                            try:
                                rel = file_path.relative_to(stage_path)
                                parts = list(rel.parts)
                                if len(parts) >= 2 and parts[0] in ("Filmes", "Series", "Porno"):
                                    if parts[0] == "Filmes" and len(parts) >= 3:
                                        inferred_name = f"{parts[1]}{file_path.suffix}"
                                    elif parts[0] == "Series" and len(parts) >= 3:
                                        inferred_name = file_path.name
                                    elif parts[0] == "Porno":
                                        inferred_name = file_path.name
                            except (ValueError, IndexError):
                                pass

                            parent = await resolve_media_parent(mongo, "", inferred_name)

                            # A identidade do arquivo usa parent + name; só o caminho exato pode ignorar o parent.
                            existing = await mongo.files.find_one({
                                "$or": [
                                    {"local_path": str(file_path)},
                                    {
                                        "name": {"$in": list(dict.fromkeys((inferred_name, file_path.name)))},
                                        "parent": parent,
                                        "status": {"$in": ["completed", "queued", "staging", "uploading", "failed"]},
                                    },
                                ]
                            })

                            if existing:
                                if existing.get("recovery_blocked"):
                                    continue
                                st = existing.get("status")
                                # Ja enviado e concluido no Telegram: remove do stage local
                                if st == "completed":
                                    safe_remove_staging_file(str(file_path), force_delete=True)
                                    continue
                                # Em fila ou enviando: garante que o local_path atualizado aponta para onde o arquivo esta
                                if st in ("queued", "staging", "uploading"):
                                    updates = {"local_path": str(file_path), "queue_identity": queue_identity(str(file_path)), "size": size, "recovery_required": False}
                                    if existing.get("local_path") != str(file_path) or existing.get("recovery_required"):
                                        await mongo.files.update_one({"_id": existing["_id"]}, {"$set": updates})
                                    continue
                                # Se estava com falha por ser duplicado, apaga do disco e limpa do banco
                                if (
                                    st == "failed"
                                    and existing.get("failed_reason") == "duplicate_target"
                                    and not existing.get("pending_parts")
                                ):
                                    safe_remove_staging_file(str(file_path), force_delete=True)
                                    await mongo.files.delete_one({"_id": existing["_id"]})
                                    continue
                                if st in ("failed", "retry_wait") and (
                                    is_deferred_upload_retry(existing) or "retry_after" in existing
                                ):
                                    retry_at = max(int(existing.get("next_retry_at") or 0), int(existing.get("retry_after") or 0))
                                    if retry_at > int(time.time()):
                                        continue
                                    updates = {"local_path": str(file_path), "queue_identity": queue_identity(str(file_path)), "size": size}
                                    if existing.get("local_path") != str(file_path) or existing.get("size") != size:
                                        await mongo.files.update_one({"_id": existing["_id"]}, {"$set": updates})
                                    now = int(time.time())
                                    await mongo.files.update_one(
                                        {
                                            "_id": existing["_id"],
                                            "status": {"$in": ["failed", "retry_wait"]},
                                            "failed_reason": existing.get("failed_reason"),
                                            "$and": [
                                                {"$or": [{"retry_after": {"$exists": False}}, {"retry_after": {"$lte": now}}]},
                                                {"$or": [{"next_retry_at": {"$exists": False}}, {"next_retry_at": {"$lte": now}}]},
                                            ],
                                        },
                                        {
                                            "$set": {
                                                "status": "queued",
                                                "local_path": str(file_path),
                                                "queue_identity": queue_identity(str(file_path)),
                                                "size": size,
                                                "mtime": file_mtime,
                                                "failed_reason": None,
                                                "failure_terminal": False,
                                                "recovery_required": False,
                                            },
                                            "$unset": {"next_retry_at": 1, "retry_after": 1},
                                        },
                                    )
                                    logger.info("Retry automático de %s liberado após a janela de reconciliação/checkpoint.", inferred_name)
                                    continue
                                if st == "retry_wait":
                                    updates = {"local_path": str(file_path), "queue_identity": queue_identity(str(file_path)), "size": size}
                                    if existing.get("local_path") != str(file_path) or existing.get("size") != size:
                                        await mongo.files.update_one({"_id": existing["_id"]}, {"$set": updates})
                                    continue
                                # Se estava com outra falha (ex: local_path_missing de quando o disco F: foi desconectado), reativa para queued!
                                await mongo.files.update_one(
                                    {"_id": existing["_id"]},
                                    {"$set": {
                                        "status": "queued",
                                        "local_path": str(file_path),
                                        "queue_identity": queue_identity(str(file_path)),
                                        "size": size,
                                        "mtime": file_mtime,
                                        "failed_reason": None,
                                    }},
                                )
                                logger.info("Stage scanner: reativado %s (local_path: %s)", inferred_name, file_path)
                                continue

                            # Arquivo novo no stage - registra como queued no MongoDB
                            doc = {
                                "type": "file",
                                "name": inferred_name,
                                "parent": parent,
                                "size": size,
                                "status": "queued",
                                "local_path": str(file_path),
                                "queue_identity": queue_identity(str(file_path)),
                                "mtime": file_mtime,
                                "ctime": file_ctime,
                                "parts": [],
                                "delete_source": False,
                            }
                            try:
                                await mongo.files.insert_one(doc)
                                logger.info("Stage scanner: novo arquivo detectado no stage e enfileirado: %s", inferred_name)
                            except DuplicateKeyError:
                                safe_remove_staging_file(str(file_path), force_delete=True)
                                logger.warning("Stage scanner: arquivo duplicado descartado do stage local: %s", file_path)
                        except Exception as e:
                            logger.warning("Stage scanner erro em %s: %s", file_path, e)
        except Exception as exc:
            logger.warning("Stage scanner aguardando: %s", exc)
        await asyncio.sleep(5)


async def upload_part_with_retries(
    worker_id, bots, target_chat_id, local_path, file_uuid, part_num, chunk_data=None,
    bot_index_offset=0, caption="", admission=None, mongo=None, file_doc_id=None,
):
    """Upload a single part with bot rotation on FloodWait.

    Instead of being pinned to one bot, this function accepts the full bots
    list and rotates to the next bot after each FloodWait.  This prevents
    one bot's rate-limit from blocking an entire batch of parts.

    Also eliminates the BytesIO double-buffer: raw bytes are passed directly
    to Pyrogram (which wraps them in InputFile internally).
    """
    chunk_name = f"{file_uuid}.part_{part_num:03d}"
    if chunk_data is None:
        async with aiofiles.open(local_path, "rb") as stream:
            await stream.seek(part_num * CHUNK_SIZE)
            chunk_data = await stream.read(CHUNK_SIZE)
    if not chunk_data:
        raise ValueError(f"Parte vazia {part_num}")
    if not bots:
        raise RuntimeError("Nenhum bot Telegram disponível para upload. Verifique os tokens configurados.")
    reservation = None
    random_id = None
    if mongo is not None and file_doc_id is not None:
        reservation, reserved_index = await reserve_part_send(
            mongo, file_doc_id, bots, target_chat_id, file_uuid, part_num,
            chunk_data, chunk_name, caption,
        )
        current_bot_idx = reserved_index
        random_id = reservation["random_id"]
    else:
        current_bot_idx = next_upload_bot_index(len(bots))
    sent_msg = None
    bot_name = None
    attempt = 1

    if reconcile_before_send:
        if lease_check is not None:
            await lease_check()
        outcome = await _try_reconcile_part(reconcile, worker_id, part_num)
        if outcome.status is TelegramPartReconciliationStatus.INCONCLUSIVE:
            raise TelegramReconciliationInconclusiveError(
                "telegram_reconciliation_inconclusive: histórico indisponível antes do retry; reprocessamento automático agendado."
            )
        sent_msg = outcome.message if outcome.status is TelegramPartReconciliationStatus.FOUND else None
        if sent_msg is not None:
            current_bot_idx = getattr(sent_msg, "_nebula_bot_index", current_bot_idx)
            bot_name = getattr(sent_msg, "_nebula_bot_name", bot_name)

    while attempt <= MAX_RETRIES and sent_msg is None:
        part_bot = bots[current_bot_idx % len(bots)]
        bot_number = bot_index_offset + (current_bot_idx % len(bots)) + 1
        bot_name = getattr(part_bot, "name", None)
        upload_started = False
        try:
            if lease_check is not None:
                await lease_check()
            if admission is not None:
                admission.ensure_active()
            started_at = time.monotonic()
            logger.info("[UPLOAD] W%s parte=%s bot=#%s iniciando", worker_id, part_num, bot_number)
            send_options = {"caption": caption}
            if random_id is not None:
                send_options["random_id"] = random_id
            sent_msg = await _send_part_on_idle_bot(
                part_bot, target_chat_id, chunk_data, chunk_name, **send_options
            )
            if sent_msg is None:
                raise RuntimeError("Telegram encerrou o upload sem retornar mensagem")
            elapsed = max(time.monotonic() - started_at, 0.001)
            logger.info(
                "[UPLOAD] W%s parte=%s bot=#%s concluida em %.1fs (%.2f MB/s)",
                worker_id, part_num, bot_number, elapsed,
                len(chunk_data) / 1024 / 1024 / elapsed,
            )
            break
        except FloodWait as e:
            w = e.value + 2
            logger.warning(
                f"[W{worker_id}] FloodWait bot#{bot_number}: {w}s, "
                f"{'retrying reserved bot' if reservation else 'rotating to next bot'}"
            )
            attempt += 1
            if reservation:
                await asyncio.sleep(w)
            else:
                current_bot_idx += 1
            if len(bots) == 1 and not reservation:
                await asyncio.sleep(w)
        except (TimeoutError, ConnectionError) as e:
            logger.warning(
                "[W%s] Timeout bot#%s: %s; rotating to next bot",
                worker_id,
                bot_number,
                e,
            )
            attempt += 1
            if not reservation:
                current_bot_idx += 1
            await asyncio.sleep(1)
        except RPCError as e:
            w = 2 ** attempt
            logger.error(f"[W{worker_id}] Erro TG ({attempt}) bot#{bot_number}: {e}")
            attempt += 1
            await asyncio.sleep(w)
        except Exception as e:
            logger.error(f"[W{worker_id}] Erro: {e}")
            attempt += 1
            await asyncio.sleep(5)
    if not sent_msg:
        raise Exception(f"Falha upload parte {part_num}")
    result = {
        "part_id": part_num,
        "tg_file": sent_msg.document.file_id,
        "tg_message": sent_msg.id,
        "file_size": len(chunk_data),
        "chunk_name": chunk_name,
        "byte_start": part_num * CHUNK_SIZE,
        "byte_end": part_num * CHUNK_SIZE + len(chunk_data) - 1,
        "caption": caption,
        "bot_index": bot_index_offset + actual_bot_index,
        "bot_name": bot_name,
        "source_sha256": source_sha256,
    }
    if reservation:
        result["bot_id"] = reservation["bot_id"]
        await persist_upload_checkpoint(
            mongo,
            {"_id": file_doc_id},
            {
                "$addToSet": {"parts": result},
                "$unset": {f"pending_parts.{part_num}": ""},
            },
            filename=os.path.basename(local_path),
            worker_id=worker_id,
        )
    return result


async def _readahead_producer(
    local_path,
    total_parts,
    queue,
    worker_id,
    start_part=0,
    start_offset=None,
):
    """Pre-read file chunks into an async queue ahead of upload workers.

    This overlaps disk I/O with network I/O: while workers upload chunk N,
    this producer is already reading chunk N+1 into memory.  The queue
    bounds memory usage to ``queue.maxsize * CHUNK_SIZE`` bytes.
    """
    async with aiofiles.open(local_path, "rb") as f:
        if start_offset is None:
            start_offset = start_part * CHUNK_SIZE
        if start_offset:
            await f.seek(start_offset)
        for part_num in range(start_part, total_parts):
            chunk_data = await f.read(CHUNK_SIZE)
            if not chunk_data:
                break
            await queue.put((part_num, chunk_data))
    # Signal end-of-stream
    await queue.put(None)
    logger.debug(f"[W{worker_id}] Read-ahead: all {total_parts} chunks queued")


class TelegramPartReconciliationStatus(Enum):
    FOUND = "found"
    NOT_FOUND = "not_found"
    INCONCLUSIVE = "inconclusive"


@dataclass(frozen=True)
class TelegramPartReconciliation:
    status: TelegramPartReconciliationStatus
    message: Any = None


class TelegramReconciliationInconclusiveError(RuntimeError):
    """Defer an automatic retry rather than resend after an uncertain lookup."""


def _telegram_message_for_part(message, bots, searcher_index, bot_index_offset, expected_uuid, expected_part, expected_digest):
    caption = str(getattr(message, "caption", None) or getattr(message, "text", None) or "").casefold()
    markers = {marker.strip() for marker in caption.split("|")}
    document = getattr(message, "document", None)
    message_id = getattr(message, "id", None)
    file_id = getattr(document, "file_id", None)
    if (
        expected_uuid not in markers
        or expected_part not in markers
        or expected_digest not in markers
        or not isinstance(message_id, int)
        or message_id <= 0
        or not isinstance(file_id, str)
        or not file_id
    ):
        return None

    sender_id = getattr(getattr(message, "from_user", None), "id", None)
    source_bot_index = next(
        (
            index for index, bot in enumerate(bots)
            if sender_id is not None and getattr(getattr(bot, "me", None), "id", None) == sender_id
        ),
        searcher_index,
    )
    source_bot = bots[source_bot_index]
    return SimpleNamespace(
        id=message_id,
        document=SimpleNamespace(file_id=file_id),
        _nebula_bot_index=source_bot_index,
        _nebula_bot_name=getattr(source_bot, "name", None),
    )


async def find_uploaded_telegram_part(
    bots, target_chat_id, file_uuid, part_num, total_parts,
    bot_index_offset=0, source_sha256=None,
):
    """Search for a matching UUID, part and digest; never infer absence from errors."""
    if not bots or not source_sha256:
        return TelegramPartReconciliation(TelegramPartReconciliationStatus.INCONCLUSIVE)
    expected_uuid = f"UUID: {file_uuid}".casefold()
    expected_part = f"PARTE: {part_num + 1}/{total_parts}".casefold()
    expected_digest = f"SHA256: {source_sha256}".casefold()
    completed_searches = 0
    lookup_failed = False

    # Any bot in the pool may have accepted this part; scan bounded pages so
    # older messages are not mistaken for absence after the first page.
    for bot_index, bot in enumerate(bots):
        search_messages = getattr(bot, "search_messages", None)
        if not callable(search_messages):
            lookup_failed = True
            continue
        try:
            offset = 0
            while offset < TELEGRAM_RECONCILIATION_MAX_MESSAGES:
                results = search_messages(
                    target_chat_id,
                    query=file_uuid,
                    offset=offset,
                    limit=TELEGRAM_RECONCILIATION_PAGE_SIZE,
                )
                if inspect.isawaitable(results):
                    results = await results
                if results is None:
                    lookup_failed = True
                    break

                page = []
                if hasattr(results, "__aiter__"):
                    async for message in results:
                        page.append(message)
                else:
                    page.extend(results)

                for message in page:
                    recovered = _telegram_message_for_part(
                        message, bots, bot_index, bot_index_offset,
                        expected_uuid, expected_part, expected_digest,
                    )
                    if recovered is not None:
                        return TelegramPartReconciliation(TelegramPartReconciliationStatus.FOUND, recovered)

                offset += len(page)
                if len(page) < TELEGRAM_RECONCILIATION_PAGE_SIZE:
                    completed_searches += 1
                    break
            else:
                lookup_failed = True
        except asyncio.CancelledError:
            raise
        except Exception as exc:
            lookup_failed = True
            logger.debug(
                "Busca de reconciliação Telegram indisponível no bot #%s (%s).",
                bot_index_offset + bot_index + 1,
                type(exc).__name__,
            )
    status = (
        TelegramPartReconciliationStatus.NOT_FOUND
        if completed_searches > 0 and not lookup_failed
        else TelegramPartReconciliationStatus.INCONCLUSIVE
    )
    return TelegramPartReconciliation(status)


async def reconcile_telegram_part_with_retries(
    bots, target_chat_id, file_uuid, part_num, total_parts,
    bot_index_offset=0, source_sha256=None,
):
    """Wait briefly for Telegram's channel search to expose an accepted send."""
    outcome = TelegramPartReconciliation(TelegramPartReconciliationStatus.INCONCLUSIVE)
    all_checks_not_found = True
    # Telegram history can lag behind sendDocument acknowledgement. Use a
    # longer bounded visibility window before classifying a part as absent.
    for check in range(6):
        outcome = await find_uploaded_telegram_part(
            bots, target_chat_id, file_uuid, part_num, total_parts,
            bot_index_offset=bot_index_offset, source_sha256=source_sha256,
        )
        if outcome.status is TelegramPartReconciliationStatus.FOUND:
            return outcome
        if outcome.status is TelegramPartReconciliationStatus.INCONCLUSIVE:
            all_checks_not_found = False
        if check < 5:
            await asyncio.sleep(2**check)
    if all_checks_not_found:
        return TelegramPartReconciliation(TelegramPartReconciliationStatus.NOT_FOUND)
    return TelegramPartReconciliation(TelegramPartReconciliationStatus.INCONCLUSIVE)


async def _try_reconcile_part(reconcile, worker_id, part_num):
    if reconcile is None:
        return TelegramPartReconciliation(TelegramPartReconciliationStatus.INCONCLUSIVE)
    try:
        result = reconcile()
        if inspect.isawaitable(result):
            result = await result
        if isinstance(result, TelegramPartReconciliation):
            outcome = result
        elif result is None:
            outcome = TelegramPartReconciliation(TelegramPartReconciliationStatus.INCONCLUSIVE)
        else:
            outcome = TelegramPartReconciliation(TelegramPartReconciliationStatus.FOUND, result)
        if outcome.status is TelegramPartReconciliationStatus.FOUND:
            logger.warning("[W%s] Parte %s recuperada do histórico Telegram; não será reenviada.", worker_id, part_num + 1)
        return outcome
    except asyncio.CancelledError:
        raise
    except Exception as exc:
        logger.debug(
            "[W%s] Reconciliação Telegram inconclusiva para parte %s (%s).",
            worker_id, part_num + 1, type(exc).__name__,
        )
        return TelegramPartReconciliation(TelegramPartReconciliationStatus.INCONCLUSIVE)


UPLOAD_LEASE_SECONDS = 300
UPLOAD_LEASE_HEARTBEAT_SECONDS = 60


class UploadLeaseLostError(RuntimeError):
    """The worker no longer owns the claimed MongoDB upload generation."""


def _upload_owner_filter(file_doc):
    lease_id = file_doc.get("lease_id")
    worker_id = file_doc.get("worker_id")
    if not file_doc.get("_id") or not lease_id or worker_id is None:
        raise UploadLeaseLostError("claim did not return a complete owner and lease token")
    return {
        "_id": file_doc["_id"],
        "worker_id": worker_id,
        "lease_id": lease_id,
        "status": "uploading",
    }


def _upload_lease_fields():
    now = int(time.time())
    return {"heartbeat_at": now, "lease_until": now + UPLOAD_LEASE_SECONDS}


async def _renew_upload_lease_for_retry(mongo, file_doc):
    """Revalidate ownership in Mongo before retrying an ambiguous Telegram send."""
    query = _upload_owner_filter(file_doc)
    query["lease_until"] = {"$gt": int(time.time())}
    result = await mongo.files.update_one(
        query,
        {"$set": _upload_lease_fields()},
    )
    if result is None or result.matched_count < 1:
        raise UploadLeaseLostError("upload claim lease changed before retry")


async def _update_owned_upload(mongo, file_doc, fields, *, unset=None, terminal=False):
    """Persist an upload mutation only while this exact claim generation owns it."""
    query = _upload_owner_filter(file_doc)
    query["lease_until"] = {"$gt": int(time.time())}
    set_fields = dict(fields)
    update = {"$set": set_fields}
    if terminal:
        update["$unset"] = {
            "worker_id": 1,
            "lease_id": 1,
            "lease_until": 1,
            "heartbeat_at": 1,
            **(unset or {}),
        }
    else:
        set_fields.update(_upload_lease_fields())
        if unset:
            update["$unset"] = unset

    result = await mongo.files.update_one(query, update)
    if result is None or result.matched_count < 1:
        raise UploadLeaseLostError("upload claim lease no longer matches")
    return result


async def _upload_lease_heartbeat(mongo, file_doc, stop_event, lost_event):
    while not stop_event.is_set():
        try:
            await asyncio.wait_for(stop_event.wait(), timeout=UPLOAD_LEASE_HEARTBEAT_SECONDS)
            return
        except (asyncio.TimeoutError, TimeoutError):
            pass

        for attempt in range(1, 4):
            try:
                query = _upload_owner_filter(file_doc)
                query["lease_until"] = {"$gt": int(time.time())}
                result = await mongo.files.update_one(query, {"$set": _upload_lease_fields()})
                if result is None or result.matched_count < 1:
                    lost_event.set()
                    logger.warning("Upload lease lost for %s; stopping this worker generation", file_doc.get("name"))
                    return
                break
            except Exception:
                if attempt == 3:
                    lost_event.set()
                    logger.exception("Could not renew upload lease for %s; failing closed", file_doc.get("name"))
                    return
                await asyncio.sleep(attempt * 2)


async def _start_upload_lease_heartbeat(mongo, file_doc):
    _upload_owner_filter(file_doc)
    stop_event = asyncio.Event()
    lost_event = asyncio.Event()
    task = asyncio.create_task(_upload_lease_heartbeat(mongo, file_doc, stop_event, lost_event))
    return stop_event, lost_event, task


async def _stop_upload_lease_heartbeat(heartbeat):
    if heartbeat is None:
        return
    stop_event, _lost_event, task = heartbeat
    stop_event.set()
    with contextlib.suppress(asyncio.CancelledError):
        await task


def _ensure_upload_lease(heartbeat):
    if heartbeat is not None and heartbeat[1].is_set():
        raise UploadLeaseLostError("upload lease heartbeat reports a stale generation")


async def upload_worker(bot, target_chat_id, mongo, worker_id, bot_index=0):
    logger.debug(f"👷 Worker #{worker_id} Pronto (bot #{bot_index + 1})")

    while True:
        try:
            task = await asyncio.wait_for(UPLOAD_QUEUE.get(), timeout=2.0)
        except TimeoutError:
            continue

        local_path = task["path"]; filename = task["filename"]; parent = task["parent"]

        # --- LOCK: Bloqueia o arquivo para o GC não apagar ---
        ACTIVE_UPLOADS.add(local_path)
        admission = None
        heartbeat = None
        # -----------------------------------------------------

        try:
            if filename.endswith(".partial"):
                continue

            if not os.path.exists(local_path):
                continue

            real_size = os.path.getsize(local_path)
            if real_size == 0:
                safe_remove_staging_file(local_path)
                continue

            parent = await resolve_media_parent(mongo, parent, filename)
            total_parts = max(1, (real_size + CHUNK_SIZE - 1) // CHUNK_SIZE)
            logger.info(f"[W{worker_id}] Iniciando upload: {filename} tamanho={real_size/1024/1024:.2f} MB partes={total_parts}")

            status_msg = None
            if UPLOAD_STATUS_MESSAGES:
                try:
                    status_msg = await bot.send_message(
                        target_chat_id,
                        f"Upload iniciado: {parent}/{filename} ({real_size/1024/1024:.2f} MB)",
                        disable_notification=True,
                    )
                except (RPCError, ConnectionError) as exc:
                    logger.debug("upload status message skipped: %s", exc)

            file_doc = await mongo.files.find_one({"name": filename, "parent": parent})
            if not file_doc:
                file_doc = await mongo.files.find_one({"name": filename, "local_path": local_path})
            if not file_doc:
                logger.warning(f"⚠️ [W{worker_id}] Metadados não encontrados: {filename}")
                continue

            admission = await acquire_worker_upload_admission(mongo, f"legacy:{worker_id}:{filename}")

            lease_id = uuid.uuid4().hex
            now = int(time.time())
            claimed_doc = await mongo.files.find_one_and_update(
                {"_id": file_doc["_id"], "status": {"$in": ["queued", "staging"]}},
                {"$set": {"parent": parent, "status": "uploading", "worker_id": worker_id, "bot_index": bot_index + 1, "started_at": int(time.time())},
                 "$unset": {"scanner_claim_id": "", "scanner_claimed_at": "", "scanner_enqueued": "", "scanner_retry_after": ""}},
                return_document=ReturnDocument.AFTER,
            )
            if not claimed_doc:
                logger.info(f"[W{worker_id}] Ignorado ja processado: {filename}")
                continue
            file_doc = claimed_doc
            heartbeat = await _start_upload_lease_heartbeat(mongo, file_doc)
            await log_queue_state(mongo, f"inicio:{filename}")

            file_uuid = str(uuid.uuid4())
            media_type = classify_media_type(parent, filename)
            parts_metadata = []
            upload_failed = False
            uploaded_bytes = 0
            total_parts = (real_size + CHUNK_SIZE - 1) // CHUNK_SIZE

            try:
                async with aiofiles.open(local_path, "rb") as f:
                    part_num = 0
                    while True:
                        _ensure_upload_lease(heartbeat)
                        chunk_data = await f.read(CHUNK_SIZE)
                        if not chunk_data:
                            break

                        chunk_name = f"{file_uuid}.part_{part_num:03d}"
                        caption = build_part_caption(media_type, filename, part_num, total_parts, file_uuid, real_size)
                        mem_file = io.BytesIO(chunk_data); mem_file.name = chunk_name
                        sent_msg = None

                        for attempt in range(1, MAX_RETRIES + 1):
                            _ensure_upload_lease(heartbeat)
                            await _renew_upload_lease_for_retry(mongo, file_doc)
                            try:
                                if admission is not None:
                                    admission.ensure_active()
                                mem_file.seek(0)
                                sent_msg = await bot.send_document(
                                    chat_id=target_chat_id,
                                    document=mem_file,
                                    file_name=chunk_name,
                                    force_document=True,
                                    caption=caption
                                )
                                break
                            except UploadLeaseLostError:
                                raise
                            except FloodWait as e:
                                w = e.value + 2; logger.warning(f"⏳ [W{worker_id}] FloodWait: {w}s")
                                if attempt < MAX_RETRIES:
                                    await _renew_upload_lease_for_retry(mongo, file_doc)
                                await asyncio.sleep(w)
                            except RPCError as e:
                                w = (2 ** attempt); logger.error(f"❌ [W{worker_id}] Erro TG ({attempt}): {e}")
                                if attempt < MAX_RETRIES:
                                    await _renew_upload_lease_for_retry(mongo, file_doc)
                                await asyncio.sleep(w)
                            except Exception as e:
                                logger.error(f"❌ [W{worker_id}] Erro: {e}")
                                if attempt < MAX_RETRIES:
                                    await _renew_upload_lease_for_retry(mongo, file_doc)
                                await asyncio.sleep(5)

                        if not sent_msg:
                            raise Exception(f"Falha upload parte {part_num}")

                        parts_metadata.append({
                            "part_id": part_num,
                            "tg_file": sent_msg.document.file_id,
                            "tg_message": sent_msg.id,
                            "file_size": len(chunk_data),
                            "chunk_name": chunk_name,
                            "byte_start": part_num * CHUNK_SIZE,
                            "byte_end": part_num * CHUNK_SIZE + len(chunk_data) - 1,
                            "caption": caption,
                            "media_type": media_type,
                            "bot_index": bot_index,
                            "bot_name": getattr(bot, "name", None),
                        })
                        uploaded_bytes += len(chunk_data)
                        part_num += 1
                        await _update_owned_upload(
                            mongo,
                            file_doc,
                            {"parts": parts_metadata, "uploaded_bytes": uploaded_bytes, "bot_index": bot_index + 1},
                        )
                        percent = uploaded_bytes / real_size * 100
                        logger.debug(
                            f"[W{worker_id}] Progresso: {filename} parte={part_num}/{total_parts} "
                            f"percentual={percent:.1f}% enviado={uploaded_bytes/1024/1024:.2f}/{real_size/1024/1024:.2f} MB"
                        )
                        if status_msg and (part_num == 1 or part_num % 5 == 0):
                            with contextlib.suppress(RPCError, ConnectionError):
                                await status_msg.edit_text(
                                    f"Upload em andamento: {parent}/{filename}\n"
                                    f"{percent:.1f}% ({uploaded_bytes/1024/1024:.2f}/{real_size/1024/1024:.2f} MB)"
                                )

            except Exception as e:
                logger.error(f"❌ [W{worker_id}] Abortado: {filename}: {e}"); upload_failed = True; Metrics.log_fail()

            if upload_failed and status_msg:
                with contextlib.suppress(RPCError, ConnectionError):
                    await status_msg.edit_text(f"Upload falhou: {parent}/{filename}")
            if upload_failed:
                with contextlib.suppress(UploadLeaseLostError):
                    await _update_owned_upload(mongo, file_doc, {"status": "failed", "failed_at": int(time.time())}, terminal=True)
                await log_queue_state(mongo, f"falha:{filename}")

            if not upload_failed:
                parts_metadata.sort(key=lambda item: item["part_id"])
                await _update_owned_upload(
                    mongo,
                    file_doc,
                    {
                            "size": real_size,
                            "media_type": media_type,
                            "part_count": total_parts,
                            "uploaded_at": int(time.time()),
                            "parts": parts_metadata,
                            "obfuscated_id": file_uuid,
                            "status": "completed",
                            "stream_bot_name": getattr(bot, "name", None),
                            "search_name": filename.lower(),
                            "search_parent": parent.lower(),
                        },
                    unset={"uploadId": 1, "local_path": 1},
                    terminal=True,
                )
                async with MongoDBPathIO._cache_lock:
                    MongoDBPathIO._memory_cache.pop(f"{parent}::{filename}", None)
                logger.info(f"[W{worker_id}] Concluido: {filename}")
                await log_queue_state(mongo, f"concluido:{filename}")
                if status_msg:
                    with contextlib.suppress(RPCError, ConnectionError):
                        await status_msg.edit_text(f"Upload concluido: {parent}/{filename}")
                Metrics.log_success(real_size)
                force_del = bool(file_doc.get("delete_source")) if file_doc else False
                safe_remove_staging_file(local_path, force_delete=force_del)

        except Exception as e:
            logger.error(f"❌ [W{worker_id}] Crítico: {e}")
        finally:
            try:
                await _stop_upload_lease_heartbeat(heartbeat)
                if admission is not None:
                    await admission.close()
            finally:
                # --- UNLOCK: Libera o arquivo ---
                ACTIVE_UPLOADS.discard(local_path)
                UPLOAD_QUEUE.task_done()

async def persist_upload_checkpoint(mongo, query, update, *, filename, worker_id):
    delay = 1
    while True:
        try:
            result = await mongo.files.update_one(query, update)
            if result.matched_count == 0:
                raise RuntimeError(f"Mongo checkpoint matched no media record for {filename}")
            return
        except (TimeoutError, ConnectionError, ConnectionFailure) as exc:
            logger.warning(
                "[W%s] Mongo indisponível ao salvar checkpoint de %s (%s); nova tentativa em %ss",
                worker_id,
                filename,
                type(exc).__name__,
                delay,
            )
            await asyncio.sleep(delay)
            delay = min(delay * 2, 30)


async def upload_worker_parallel(bots, target_chat_id, mongo, worker_id):
    """Upload worker with bot rotation and read-ahead.

    Each worker now receives the full ``bots[]`` list so that parts within
    a batch are distributed across bots, and a single bot's FloodWait
    doesn't block the entire batch.  A read-ahead producer overlaps disk
    I/O with network I/O by pre-filling an async queue of chunks.
    """
    logger.debug(f"Worker #{worker_id} pronto (bots={len(bots)}, partes={PART_WORKERS_PER_FILE})")
    while True:
        try:
            get_fn = getattr(UPLOAD_QUEUE, "get_large", None)
            if callable(get_fn):
                task = await asyncio.wait_for(get_fn(fallback_to_small=True), timeout=2.0)
            else:
                task = await asyncio.wait_for(UPLOAD_QUEUE.get(), timeout=2.0)
        except TimeoutError:
            continue

        local_path = task["path"]
        filename = task["filename"]
        parent = task["parent"]
        ACTIVE_UPLOADS.add(local_path)
        producer_task = None
        admission = None
        heartbeat = None
        try:
            if filename.endswith(".partial") or not os.path.exists(local_path):
                continue
            real_size = os.path.getsize(local_path)
            if real_size == 0:
                safe_remove_staging_file(local_path)
                continue

            parent = await resolve_media_parent(mongo, parent, filename)
            file_doc = await mongo.files.find_one({"name": filename, "parent": parent})
            if not file_doc:
                file_doc = await mongo.files.find_one({"name": filename, "local_path": local_path})
            if not file_doc:
                logger.warning(f"[W{worker_id}] Metadados nao encontrados: {filename}")
                continue

            admission = await acquire_worker_upload_admission(mongo, f"parallel:{worker_id}:{filename}")

            lease_id = uuid.uuid4().hex
            now = int(time.time())
            file_doc = await mongo.files.find_one_and_update(
                {"_id": file_doc["_id"], "status": {"$in": ["queued", "staging"]}},
                {"$set": {"parent": parent, "status": "uploading", "worker_id": worker_id, "started_at": int(time.time())},
                 "$unset": {"scanner_claim_id": "", "scanner_claimed_at": "", "scanner_enqueued": "", "scanner_retry_after": ""}},
                return_document=ReturnDocument.AFTER,
            )
            if not file_doc:
                logger.info(f"[W{worker_id}] Ignorado ja processado: {filename}")
                continue
            heartbeat = await _start_upload_lease_heartbeat(mongo, file_doc)
            await log_queue_state(mongo, f"inicio:{filename}")

            total_parts = max(1, (real_size + CHUNK_SIZE - 1) // CHUNK_SIZE)
            parts_metadata = get_uploaded_parts_by_id(file_doc.get("parts"), total_parts, real_size)
            uploaded_part_ids = {part["part_id"] for part in parts_metadata}
            resume_part = next((part_id for part_id in range(total_parts) if part_id not in uploaded_part_ids), total_parts)
            uploaded_bytes = sum(int(part["file_size"]) for part in parts_metadata)
            if uploaded_bytes > real_size:
                raise RuntimeError(
                    f"Metadados excedem arquivo: {uploaded_bytes}/{real_size} bytes"
                )
            logger.info(
                f"[W{worker_id}] Iniciando upload: {filename} "
                f"tamanho={real_size/1024/1024:.2f} MB partes={total_parts} "
                f"paralelo={PART_WORKERS_PER_FILE} bots={len(bots)}"
            )
            first_chunk_name = parts_metadata[0].get("chunk_name", "") if parts_metadata else ""
            pending_uuid = next((
                part.get("upload_uuid")
                for part in (file_doc.get("pending_parts") or {}).values()
                if isinstance(part, dict) and part.get("upload_uuid")
            ), None)
            suggested_uuid = (
                first_chunk_name.rsplit(".part_", 1)[0]
                if ".part_" in first_chunk_name
                else pending_uuid or file_doc.get("obfuscated_id") or str(uuid.uuid4())
            )
            file_uuid = suggested_uuid
            if resume_part:
                logger.info(
                    "[W%s] Retomando %s na parte %s/%s (%.2f MB ja enviados)",
                    worker_id,
                    filename,
                    resume_part,
                    total_parts,
                    uploaded_bytes / 1024 / 1024,
                )

            # --- Read-ahead: start producer that fills a bounded queue ---
            readahead_queue: asyncio.Queue = asyncio.Queue(
                maxsize=PART_WORKERS_PER_FILE
            )
            producer_task = asyncio.create_task(
                _readahead_producer(
                    local_path,
                    total_parts,
                    readahead_queue,
                    worker_id,
                    resume_part,
                    resume_part * CHUNK_SIZE,
                )
            )

            for start_part in range(resume_part, total_parts, PART_WORKERS_PER_FILE):
                _ensure_upload_lease(heartbeat)
                batch_end = min(start_part + PART_WORKERS_PER_FILE, total_parts)
                batch_size = batch_end - start_part

                # Collect pre-read chunks from the queue (or fallback to disk)
                chunk_map: dict[int, bytes] = {}
                for _ in range(batch_size):
                    try:
                        item = readahead_queue.get_nowait()
                    except asyncio.QueueEmpty:
                        get_task = asyncio.create_task(readahead_queue.get())
                        try:
                            done, _ = await asyncio.wait(
                                (get_task, producer_task),
                                return_when=asyncio.FIRST_COMPLETED,
                            )
                            if get_task not in done:
                                await producer_task
                                item = await readahead_queue.get()
                            else:
                                item = get_task.result()
                        finally:
                            if not get_task.done():
                                get_task.cancel()
                                with contextlib.suppress(asyncio.CancelledError):
                                    await get_task
                    if item is None:
                        break
                    part_num, chunk_data = item
                    chunk_map[part_num] = chunk_data

                media_type = classify_media_type(parent, filename)

                # Upload each part in the batch — bot rotation happens
                # inside upload_part_with_retries via the bots[] list.
                async def _upload_one(
                    pn: int,
                    heartbeat=heartbeat,
                    chunk_map=chunk_map,
                    local_path=local_path,
                    media_type=media_type,
                    filename=filename,
                    total_parts=total_parts,
                    file_uuid=file_uuid,
                    real_size=real_size,
                    journal=journal,
                    source_mtime_ns=source_mtime_ns,
                    admission=admission,
                    file_doc=file_doc,
                    pending_parts=pending_parts,
                ) -> dict:
                    _ensure_upload_lease(heartbeat)
                    chunk_data = chunk_map.get(pn)
                    if chunk_data is None:
                        async with aiofiles.open(local_path, "rb") as source_stream:
                            await source_stream.seek(pn * CHUNK_SIZE)
                            chunk_data = await source_stream.read(CHUNK_SIZE)
                    source_sha256 = compute_part_sha256(chunk_data)
                    caption = build_part_caption(media_type, filename, pn, total_parts, file_uuid, real_size, source_sha256)
                    reconcile = None
                    on_success = None
                    if journal is not None:
                        try:
                            await asyncio.to_thread(
                                journal.mark_pending, file_uuid, real_size, source_mtime_ns,
                                total_parts, CHUNK_SIZE, pn, source_sha256,
                            )
                        except OSError as exc:
                            raise UploadCheckpointUnavailableError(
                                "upload_checkpoint_unavailable: não foi possível persistir a intenção antes do envio."
                            ) from exc

                        async def reconcile():
                            return await reconcile_telegram_part_with_retries(
                                bots, target_chat_id, file_uuid, pn, total_parts,
                                bot_index_offset=1, source_sha256=source_sha256,
                            )

                        async def on_success(part_result):
                            try:
                                await asyncio.to_thread(
                                    journal.save_part, file_uuid, real_size, source_mtime_ns,
                                    total_parts, CHUNK_SIZE, part_result,
                                )
                            except OSError as exc:
                                raise UploadCheckpointUnavailableError(
                                    "upload_checkpoint_unavailable: Telegram respondeu, mas a confirmação local não pôde ser persistida."
                                ) from exc

                    return await upload_part_with_retries(
                        worker_id, bots, target_chat_id, local_path, file_uuid, pn, chunk_data, 1,
                        caption=caption, admission=admission, mongo=mongo, file_doc_id=file_doc["_id"]
                    )

                results = await asyncio.gather(
                    *[_upload_one(pn) for pn in range(start_part, batch_end) if pn not in uploaded_part_ids],
                    return_exceptions=True,
                )
                completed_parts = [result for result in results if not isinstance(result, BaseException)]
                upload_errors = [result for result in results if isinstance(result, BaseException)]
                if completed_parts:
                    parts_metadata.extend(completed_parts)
                    parts_metadata.sort(key=lambda item: item["part_id"])
                    uploaded_part_ids.update(item["part_id"] for item in completed_parts)
                    uploaded_bytes += sum(item["file_size"] for item in completed_parts)
                    stream_bot_name = next((item.get("bot_name") for item in parts_metadata if item.get("bot_name")), None)
                    await persist_upload_checkpoint(
                        mongo,
                        {"_id": file_doc["_id"]},
                        {"$set": {"uploaded_bytes": uploaded_bytes, "parts": parts_metadata, "stream_bot_name": stream_bot_name}},
                        filename=filename,
                        worker_id=worker_id,
                    )
                if upload_errors:
                    raise upload_errors[0]
                percent = uploaded_bytes / real_size * 100
                logger.debug(
                    f"[W{worker_id}] Progresso: {filename} parte={batch_end}/{total_parts} "
                    f"percentual={percent:.1f}% enviado={uploaded_bytes/1024/1024:.2f}/{real_size/1024/1024:.2f} MB"
                )

            # Ensure producer finishes cleanly
            if not producer_task.done():
                producer_task.cancel()
                with contextlib.suppress(asyncio.CancelledError):
                    await producer_task

            if len(parts_metadata) != total_parts or uploaded_bytes != real_size:
                raise RuntimeError(
                    f"Upload incompleto: partes={len(parts_metadata)}/{total_parts} "
                    f"bytes={uploaded_bytes}/{real_size}"
                )
            parts_metadata.sort(key=lambda item: item["part_id"])
            stream_bot_name = next(
                (item.get("bot_name") for item in parts_metadata if item.get("bot_name")),
                None,
            )
            await persist_upload_checkpoint(
                mongo,
                {"_id": file_doc["_id"]},
                {
                        "size": real_size,
                        "media_type": media_type,
                        "part_count": total_parts,
                        "uploaded_at": int(time.time()),
                        "parts": parts_metadata,
                        "obfuscated_id": file_uuid,
                        "status": "completed",
                        "stream_bot_name": stream_bot_name,
                        "search_name": filename.lower(),
                        "search_parent": parent.lower(),
                    },
                    "$unset": {"uploadId": 1, "local_path": 1},
                },
                filename=filename,
                worker_id=worker_id,
            )
            if journal is not None:
                try:
                    await asyncio.to_thread(journal.delete, file_uuid)
                except OSError as exc:
                    logger.warning("Não foi possível remover checkpoint concluído do Nebula (%s).", type(exc).__name__)
            async with MongoDBPathIO._cache_lock:
                MongoDBPathIO._memory_cache.pop(f"{parent}::{filename}", None)
            logger.info(f"[W{worker_id}] Concluido: {filename}")
            await log_queue_state(mongo, f"concluido:{filename}")
            Metrics.log_success(real_size)
            force_del = bool(file_doc.get("delete_source")) if file_doc else False
            safe_remove_staging_file(local_path, force_delete=force_del)
        except Exception as exc:
            logger.error(f"[W{worker_id}] Abortado: {filename}: {exc}")
            Metrics.log_fail()
            deferred = isinstance(
                exc, (TelegramReconciliationInconclusiveError, UploadCheckpointUnavailableError)
            )
            failure_fields = {
                "status": "retry_wait" if deferred else "failed",
                "failed_at": int(time.time()),
                "failed_reason": str(exc),
                "failure_terminal": not deferred,
            }
            if deferred:
                failure_fields["next_retry_at"] = int(time.time()) + 60
            with contextlib.suppress(Exception):
                await _update_owned_upload(
                    mongo,
                    file_doc,
                    failure_fields,
                    terminal=True,
                )
            await log_queue_state(mongo, f"falha:{filename}")
        finally:
            try:
                if producer_task is not None:
                    if not producer_task.done():
                        producer_task.cancel()
                    with contextlib.suppress(asyncio.CancelledError, Exception):
                        await producer_task
            finally:
                try:
                    await _stop_upload_lease_heartbeat(heartbeat)
                    if admission is not None:
                        await admission.close()
                finally:
                    ACTIVE_UPLOADS.discard(local_path)
                    UPLOAD_QUEUE.task_done()


async def upload_small_file_worker(bots, target_chat_id, mongo, worker_id):
    """Dedicated fast-lane worker for small files (<= 50MB, e.g. .jpg, .png, .nfo, subtitles).

    Bypasses read-ahead chunking and multi-part overhead, uploading single-part files directly
    across rotating bots to clear the queue and free staging disk space immediately.
    """
    logger.debug(f"[SmallW#{worker_id}] Pronto (bots={len(bots)})")
    while True:
        try:
            get_fn = getattr(UPLOAD_QUEUE, "get_small", None)
            if callable(get_fn):
                task = await asyncio.wait_for(get_fn(), timeout=2.0)
            else:
                task = await asyncio.wait_for(UPLOAD_QUEUE.get(), timeout=2.0)
        except TimeoutError:
            continue

        local_path = task["path"]
        filename = task["filename"]
        parent = task["parent"]
        ACTIVE_UPLOADS.add(local_path)
        admission = None
        heartbeat = None
        try:
            if filename.endswith(".partial") or not os.path.exists(local_path):
                continue
            real_size = os.path.getsize(local_path)
            if real_size == 0:
                safe_remove_staging_file(local_path)
                continue

            # If misrouted or file grew beyond small threshold, route to large queue
            if real_size > SMALL_FILE_MAX_BYTES:
                await UPLOAD_QUEUE.put({"path": local_path, "filename": filename, "parent": parent, "size": real_size})
                continue

            parent = await resolve_media_parent(mongo, parent, filename)
            file_doc = await mongo.files.find_one({"name": filename, "parent": parent})
            if not file_doc:
                file_doc = await mongo.files.find_one({"name": filename, "local_path": local_path})
            if not file_doc:
                logger.warning(f"[SmallW{worker_id}] Metadados nao encontrados: {filename}")
                continue

            admission = await acquire_worker_upload_admission(mongo, f"small:{worker_id}:{filename}")

            lease_id = uuid.uuid4().hex
            now = int(time.time())
            file_doc = await mongo.files.find_one_and_update(
                {"_id": file_doc["_id"], "status": {"$in": ["queued", "staging"]}},
                {"$set": {"parent": parent, "status": "uploading", "worker_id": f"small_{worker_id}", "started_at": int(time.time())},
                 "$unset": {"scanner_claim_id": "", "scanner_claimed_at": "", "scanner_enqueued": "", "scanner_retry_after": ""}},
                return_document=ReturnDocument.AFTER,
            )
            if not file_doc:
                logger.info(f"[SmallW{worker_id}] Ignorado ja processado: {filename}")
                continue
            heartbeat = await _start_upload_lease_heartbeat(mongo, file_doc)
            await log_queue_state(mongo, f"inicio:{filename}")

            media_type = classify_media_type(parent, filename)
            parts_metadata = get_uploaded_parts_by_id(file_doc.get("parts"), 1, real_size)
            first_chunk_name = parts_metadata[0].get("chunk_name", "") if parts_metadata else ""
            pending_uuid = next((
                part.get("upload_uuid")
                for part in (file_doc.get("pending_parts") or {}).values()
                if isinstance(part, dict) and part.get("upload_uuid")
            ), None)
            suggested_uuid = (
                first_chunk_name.rsplit(".part_", 1)[0]
                if ".part_" in first_chunk_name
                else pending_uuid or file_doc.get("obfuscated_id") or str(uuid.uuid4())
            )
            file_uuid = suggested_uuid
            if parts_metadata:
                part_result = parts_metadata[0]
            else:
                async with aiofiles.open(local_path, "rb") as f:
                    chunk_data = await f.read()

                caption = build_part_caption(media_type, filename, 0, 1, file_uuid, real_size)
                part_result = await upload_part_with_retries(
                    f"S{worker_id}", bots, target_chat_id, local_path, file_uuid, 0, chunk_data, 1,
                    caption=caption, admission=admission, mongo=mongo, file_doc_id=file_doc["_id"]
                )
                parts_metadata = [part_result]

            stream_bot_name = part_result.get("bot_name")
            await persist_upload_checkpoint(
                mongo,
                {"_id": file_doc["_id"]},
                {
                        "size": real_size,
                        "media_type": media_type,
                        "part_count": 1,
                        "uploaded_at": int(time.time()),
                        "parts": parts_metadata,
                        "obfuscated_id": file_uuid,
                        "status": "completed",
                        "stream_bot_name": stream_bot_name,
                        "search_name": filename.lower(),
                        "search_parent": parent.lower(),
                    },
                    "$unset": {"uploadId": 1, "local_path": 1},
                },
                filename=filename,
                worker_id=f"S{worker_id}",
            )
            if journal is not None:
                try:
                    await asyncio.to_thread(journal.delete, file_uuid)
                except OSError as exc:
                    logger.warning("Não foi possível remover checkpoint concluído do Nebula (%s).", type(exc).__name__)
            async with MongoDBPathIO._cache_lock:
                MongoDBPathIO._memory_cache.pop(f"{parent}::{filename}", None)
            logger.info(f"[SmallW{worker_id}] Concluido: {filename} ({real_size / 1024:.1f} KB)")
            await log_queue_state(mongo, f"concluido:{filename}")
            Metrics.log_success(real_size)
            force_del = bool(file_doc.get("delete_source")) if file_doc else False
            safe_remove_staging_file(local_path, force_delete=force_del)
        except Exception as exc:
            logger.error(f"[SmallW{worker_id}] Abortado: {filename}: {exc}")
            Metrics.log_fail()
            deferred = isinstance(
                exc, (TelegramReconciliationInconclusiveError, UploadCheckpointUnavailableError)
            )
            failure_fields = {
                "status": "retry_wait" if deferred else "failed",
                "failed_at": int(time.time()),
                "failed_reason": str(exc),
                "failure_terminal": not deferred,
            }
            if deferred:
                failure_fields["next_retry_at"] = int(time.time()) + 60
            with contextlib.suppress(Exception):
                await _update_owned_upload(
                    mongo,
                    file_doc,
                    failure_fields,
                    terminal=True,
                )
            await log_queue_state(mongo, f"falha:{filename}")
        finally:
            try:
                await _stop_upload_lease_heartbeat(heartbeat)
                if admission is not None:
                    await admission.close()
            finally:
                ACTIVE_UPLOADS.discard(local_path)
                UPLOAD_QUEUE.task_done()


async def resolve_channel(bot):
    raw_chat = environ.get("CHAT_ID")
    target_chat = int(raw_chat) if raw_chat and raw_chat.lstrip("-").isdigit() else raw_chat

    logger.info("🔍 Verificando acesso ao canal...")

    try:
        chat = await bot.get_chat(target_chat)
        logger.info(f"✅ Canal Confirmado: {chat.title} (ID: {chat.id})")
        try:
            await bot.send_message(
                chat.id,
                "🔄 Nebula FTP MonoBot Conectado",
                disable_notification=True,
            )
        except (RPCError, ConnectionError) as exc:
            logger.debug("startup ping skipped: %s", exc)
        return chat.id
    except Exception as e:
        logger.critical(f"❌ Canal inválido '{target_chat}': {e}"); return None

def http_headers(status, content_type, body=b"", extra=None, include_body=True):
    reason = {
        200: "OK",
        206: "Partial Content",
        400: "Bad Request",
        401: "Unauthorized",
        404: "Not Found",
        416: "Range Not Satisfiable",
        500: "Server Error",
    }.get(status, "OK")
    headers = {
        "Content-Type": content_type,
        "Content-Length": str(len(body)),
        "Connection": "close",
    }
    if extra:
        headers.update(extra)
    head = [f"HTTP/1.1 {status} {reason}", *[f"{k}: {v}" for k, v in headers.items()], "", ""]
    return "\r\n".join(head).encode("utf-8") + (body if include_body else b"")


async def http_write_json(writer, data, status=200, head_only=False):
    body = json.dumps(data, ensure_ascii=False).encode("utf-8")
    writer.write(http_headers(status, "application/json; charset=utf-8", body, include_body=not head_only))
    await writer.drain()


async def list_completed_files(mongo, query, limit):
    limit = min(max(int(limit or 100), 1), 500)
    criteria: dict[str, Any] = {"type": "file", "status": "completed", "parts.0": {"$exists": True}}
    if query:
        search = _search_key(query)
        if search:
            criteria["search_name"] = {"$gte": search, "$lt": f"{search}\uffff"}
    cursor = mongo.files.find(criteria, {"name": 1, "parent": 1, "size": 1, "uploaded_at": 1})
    if query:
        cursor = cursor.hint("type_1_status_1_search_name_1_uploaded_at_-1")
        cursor = cursor.sort("search_name", 1)
    else:
        cursor = cursor.sort("uploaded_at", -1)
    cursor = cursor.limit(limit)
    files = []
    async for doc in cursor:
        files.append({
            "id": str(doc["_id"]),
            "name": doc.get("name", ""),
            "parent": doc.get("parent", ""),
            "path": f"{doc.get('parent', '')}/{doc.get('name', '')}",
            "size": doc.get("size", 0),
            "uploaded_at": doc.get("uploaded_at"),
            "stream": f"/stream?id={quote(str(doc['_id']))}",
            "play": f"/play?id={quote(str(doc['_id']))}",
        })
    return files


async def http_index(writer, mongo, query, head_only=False):
    files = await list_completed_files(mongo, query, 100)
    rows = "\n".join(
        f"<tr><td>{escape(f['path'])}</td><td>{f['size']}</td>"
        f"<td><a href='{f['play']}'>assistir</a> | <a href='{f['stream']}'>baixar</a></td></tr>"
        for f in files
    )
    body = f"""<!doctype html>
<meta charset="utf-8">
<title>Nebula Stream</title>
<style>body{{font-family:Arial,sans-serif;margin:24px}}input{{width:420px;max-width:90%}}td{{padding:6px 10px;border-bottom:1px solid #ddd}}</style>
<h1>Nebula Stream</h1>
<form><input name="q" value="{escape(query)}" placeholder="Buscar filme ou serie"><button>Buscar</button></form>
<p>{len(files)} arquivo(s)</p>
<table>{rows}</table>""".encode("utf-8")
    writer.write(http_headers(200, "text/html; charset=utf-8", body, include_body=not head_only))
    await writer.drain()


async def http_player(writer, mongo, file_id, head_only=False):
    try:
        obj_id = ObjectId(file_id)
    except Exception:
        writer.write(
            http_headers(
                400,
                "text/plain; charset=utf-8",
                b"id invalido",
                include_body=not head_only,
            )
        )
        await writer.drain()
        return
    doc = await mongo.files.find_one({"_id": obj_id, "status": "completed"}, {"name": 1})
    if not doc:
        writer.write(
            http_headers(
                404,
                "text/plain; charset=utf-8",
                b"arquivo nao encontrado",
                include_body=not head_only,
            )
        )
        await writer.drain()
        return
    name = str(doc.get("name", "media"))
    direct = os.path.splitext(name)[1].lower() in {".mp4", ".m4v", ".webm", ".ogg", ".ogv"}
    source = f"/stream?id={quote(file_id)}" if direct else f"/transcode?id={quote(file_id)}"
    body = f"""<!doctype html>
<meta charset="utf-8">
<title>{escape(name)}</title>
<style>html,body{{margin:0;background:#000;height:100%}}video{{width:100%;height:100%;object-fit:contain}}</style>
<video controls autoplay src="{source}"></video>""".encode("utf-8")
    writer.write(http_headers(200, "text/html; charset=utf-8", body, include_body=not head_only))
    await writer.drain()


async def _transcode_completed_file(writer, mongo, file_id, head_only=False):
    try:
        obj_id = ObjectId(file_id)
    except Exception:
        writer.write(
            http_headers(
                400,
                "text/plain; charset=utf-8",
                b"id invalido",
                include_body=not head_only,
            )
        )
        await writer.drain()
        return
    doc = await mongo.files.find_one(
        {"_id": obj_id, "status": "completed"},
        {"name": 1},
    )
    if not doc:
        writer.write(
            http_headers(
                404,
                "text/plain; charset=utf-8",
                b"arquivo nao encontrado",
                include_body=not head_only,
            )
        )
        await writer.drain()
        return
    if head_only:
        writer.write(http_headers(200, "video/mp4"))
        await writer.drain()
        return
    input_url = f"http://127.0.0.1:{STREAM_PORT}/stream?id={quote(file_id)}"
    extension = os.path.splitext(str(doc.get("name", "")))[1].lower()
    codec_args = (
        ["-map", "0:v:0", "-map", "0:a:0?", "-c", "copy", "-sn"]
        if extension == ".mkv"
        else ["-c:v", "libx264", "-preset", "ultrafast", "-g", "48",
              "-keyint_min", "48", "-sc_threshold", "0", "-c:a", "aac"]
    )
    process = await asyncio.create_subprocess_exec(
        "ffmpeg", "-loglevel", "error", "-probesize", "8M",
        "-analyzeduration", "5M", "-seekable", "0", "-i", input_url, *codec_args,
        "-movflags", "frag_keyframe+empty_moov+default_base_moof",
        "-f", "mp4", "pipe:1",
        stdout=asyncio.subprocess.PIPE,
        stderr=asyncio.subprocess.DEVNULL,
        creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0,
    )
    writer.write(
        b"HTTP/1.1 200 OK\r\nContent-Type: video/mp4\r\n"
        b"Cache-Control: no-store\r\nTransfer-Encoding: chunked\r\n"
        b"Connection: close\r\n\r\n"
    )
    await writer.drain()
    try:
        while chunk := await process.stdout.read(1024 * 1024):
            writer.write(f"{len(chunk):X}\r\n".encode("ascii") + chunk + b"\r\n")
            await writer.drain()
        writer.write(b"0\r\n\r\n")
        await writer.drain()
    finally:
        if process.returncode is None:
            process.terminate()
        with contextlib.suppress(Exception):
            await process.wait()


async def transcode_completed_file(writer, mongo, file_id, head_only=False):
    if head_only:
        await _transcode_completed_file(writer, mongo, file_id, True)
        return
    async with get_transcode_semaphore():
        await _transcode_completed_file(writer, mongo, file_id, head_only)


def parse_range(value, size):
    """Re-export shim. Canonical implementation lives in ``ftp.range``.

    Kept here because a few legacy callers (and the inline HTTP streaming
    endpoint) still import ``parse_range`` from this module. New code
    should import directly from ``ftp.range``.
    """
    return _parse_range(value, size)


async def stream_completed_file(writer, mongo, bots, file_id, range_header, head_only=False):
    try:
        obj_id = ObjectId(file_id)
    except Exception:
        virtual_path = PurePosixPath("/" + str(file_id).replace("\\", "/"))
        if ".." in virtual_path.parts:
            virtual_path = PurePosixPath("/")
        node = await MongoDBPathIO().get_node(virtual_path)
        obj_id = node.id if node else None
    doc = await mongo.files.find_one({"_id": obj_id, "type": "file", "status": "completed", "parts.0": {"$exists": True}}) if obj_id else None
    if not doc:
        writer.write(
            http_headers(
                404,
                "text/plain; charset=utf-8",
                b"arquivo nao encontrado",
                include_body=not head_only,
            )
        )
        await writer.drain()
        return
    size = int(doc.get("size") or 0)
    start, end, status = parse_range(range_header, size)
    if status == 416:
        writer.write(
            http_headers(
                416,
                "text/plain; charset=utf-8",
                b"",
                {"Content-Range": f"bytes */{max(size, 0)}"},
                include_body=not head_only,
            )
        )
        await writer.drain()
        return
    if size <= 0 or start > end:
        writer.write(
            http_headers(
                404,
                "text/plain; charset=utf-8",
                b"arquivo vazio",
                include_body=not head_only,
            )
        )
        await writer.drain()
        return
    filename = str(doc.get("name", "media.bin")).replace('"', "").replace("\r", "").replace("\n", "")
    content_type, _ = mimetypes.guess_type(filename)
    if not content_type:
        content_type = "application/octet-stream"
    length = end - start + 1
    headers = {
        "Content-Length": str(length),
        "Accept-Ranges": "bytes",
        "Content-Disposition": f'inline; filename="{filename}"',
        "Content-Type": content_type,
    }
    if status == 206:
        headers["Content-Range"] = f"bytes {start}-{end}/{size}"
    reason = "Partial Content" if status == 206 else "OK"
    writer.write(
        (f"HTTP/1.1 {status} {reason}\r\n" + "\r\n".join(f"{k}: {v}" for k, v in headers.items()) + "\r\n\r\n").encode("utf-8")
    )
    await writer.drain()
    if head_only:
        return
    reader = MongoDBMemoryIO(Node(**doc), "rb", bots, mongo)
    await reader.seek(start)
    sent = 0
    async for chunk in reader.iter_by_block(1024 * 1024):
        if sent >= length:
            break
        data = chunk[: length - sent]
        writer.write(data)
        await writer.drain()
        sent += len(data)


async def handle_http_client(reader, writer, mongo, bots):
    try:
        request = await reader.readuntil(b"\r\n\r\n")
        lines = request.decode("iso-8859-1", errors="replace").split("\r\n")
        method, target, _ = lines[0].split(" ", 2)
        headers = {}
        for line in lines[1:]:
            if ":" in line:
                key, value = line.split(":", 1)
                headers[key.lower()] = value.strip()
        if method not in {"GET", "HEAD"}:
            writer.write(http_headers(400, "text/plain; charset=utf-8", b"metodo invalido"))
            await writer.drain()
            return
        head_only = method == "HEAD"
        peer_host = writer.get_extra_info("peername", ("", 0))[0]
        url = urlsplit(target)
        params = parse_qs(url.query)
        bearer_valid = hmac.compare_digest(headers.get("authorization", ""), f"Bearer {STREAM_TOKEN}")
        query_token_valid = hmac.compare_digest(params.get("token", [""])[0], STREAM_TOKEN)
        if STREAM_TOKEN and not is_loopback_host(str(peer_host)) and not (bearer_valid or query_token_valid):
            writer.write(
                http_headers(
                    401,
                    "application/json; charset=utf-8",
                    b'{"error":"unauthorized"}',
                    {"WWW-Authenticate": "Bearer", "Cache-Control": "no-store"},
                    include_body=not head_only,
                )
            )
            await writer.drain()
            return
        if url.path == "/health":
            await http_write_json(writer, {"status": "ready", "engine": "python", "pid": os.getpid()}, head_only=head_only)
        elif url.path == "/api/files":
            await http_write_json(
                writer,
                await list_completed_files(mongo, params.get("q", [""])[0], params.get("limit", ["100"])[0]),
                head_only=head_only,
            )
        elif url.path == "/play":
            await http_player(writer, mongo, params.get("id", [""])[0], head_only)
        elif url.path == "/transcode":
            await transcode_completed_file(writer, mongo, params.get("id", [""])[0], head_only)
        elif url.path == "/stream":
            await stream_completed_file(
                writer,
                mongo,
                bots,
                params.get("id", [""])[0],
                headers.get("range"),
                head_only,
            )
        else:
            await http_index(writer, mongo, params.get("q", [""])[0], head_only)
    except Exception as exc:
        if isinstance(exc, (ConnectionResetError, BrokenPipeError, asyncio.IncompleteReadError)):
            logger.debug("HTTP stream desconectado: %s", exc)
        else:
            logger.warning("HTTP stream erro: %s", exc)
        with contextlib.suppress(Exception):
            writer.write(http_headers(500, "text/plain; charset=utf-8", b"erro interno"))
            await writer.drain()
    finally:
        writer.close()
        with contextlib.suppress(Exception):
            await writer.wait_closed()


async def start_http_stream_server(mongo, bots):
    server = await asyncio.start_server(lambda r, w: handle_http_client(r, w, mongo, bots), STREAM_HOST, STREAM_PORT)
    logger.info("HTTP Stream local: http://%s:%s", STREAM_HOST, STREAM_PORT)
    return server

def get_required_config():
    if PASSIVE_PORTS_ERROR:
        raise RuntimeError(f"PASSIVE_PORTS invalido: {PASSIVE_PORTS_ERROR}")
    if not is_loopback_host(STREAM_HOST) and len(STREAM_TOKEN) < 32:
        raise RuntimeError("STREAM_TOKEN must contain at least 32 characters for non-loopback streaming")
    missing = [key for key in ("API_ID", "API_HASH", "MONGODB", "CHAT_ID") if not environ.get(key)]
    tokens = [t.strip() for t in (environ.get("BOT_TOKENS") or environ.get("BOT_TOKEN") or "").split(",") if t.strip()]
    if not tokens:
        missing.append("BOT_TOKENS")
    if missing:
        raise RuntimeError(f"Configuração ausente no .env: {', '.join(missing)}")
    try:
        api_id = int(environ["API_ID"])
    except ValueError as exc:
        raise RuntimeError("API_ID precisa ser um número inteiro.") from exc
    return api_id, environ["API_HASH"], tokens

async def garbage_collector(mongo):
    """Periodically clean up stale upload records and orphaned staging files."""
    GC_INTERVAL = int(environ.get("GC_INTERVAL", "300"))  # every 5 minutes
    STALE_AGE = int(environ.get("GC_STALE_AGE", "86400"))  # 24 hours
    while True:
        try:
            cutoff = int(time.time()) - STALE_AGE
            # Remove failed records older than STALE_AGE
            result = await mongo.files.delete_many({
                "type": "file",
                "status": "failed",
                "failed_at": {"$lt": cutoff},
                "$or": [
                    {"pending_parts": {"$exists": False}},
                    {"pending_parts": {}},
                ],
            })
            if result.deleted_count:
                logger.info("GC: removidos %s registros falhos antigos.", result.deleted_count)

            # Limpa duplicados marcados como failed e apaga arquivos locais
            await cleanup_duplicate_target_records(mongo)

            # Remove staging records whose local_path no longer exists
            stale_staging = [
                doc async for doc in mongo.files.find(
                    {
                        "type": "file", "status": "staging", "local_path": {"$exists": True},
                        "$or": [{"pending_parts": {"$exists": False}}, {"pending_parts": {}}],
                    },
                    {"_id": 1, "local_path": 1, "staged_at": 1},
                )
                if (
                    doc.get("local_path")
                    and not os.path.exists(doc["local_path"])
                    and (doc.get("staged_at", 0) or 0) < cutoff
                )
            ]
            if stale_staging:
                ids = [d["_id"] for d in stale_staging]
                await mongo.files.delete_many({"_id": {"$in": ids}})
                logger.info("GC: removidos %s registros staging sem arquivo local.", len(ids))
        except Exception as exc:
            logger.debug("GC erro (não crítico): %s", exc)
        await asyncio.sleep(GC_INTERVAL)


async def folder_watcher(mongo):
    """Watch staging directories for new files and enqueue them for upload.
    Delegates to the stats_reporter coroutine which already implements this logic."""
    await stats_reporter(mongo)


async def enqueue_upload_if_available(task):
    """Keep MongoDB as the durable queue while no Telegram bot can upload."""
    if not MongoDBPathIO.tg:
        return False
    await UPLOAD_QUEUE.put(task)
    return True


async def _supervisor_lease_is_alive(port: int, token: str) -> bool:
    """Check that the owning MulletaFlix process still supervises this worker."""
    writer = None
    try:
        reader, writer = await asyncio.wait_for(
            asyncio.open_connection("127.0.0.1", port), timeout=2
        )
        writer.write(json.dumps({"action": "heartbeat", "token": token}).encode() + b"\n")
        await writer.drain()
        response = await asyncio.wait_for(reader.readline(), timeout=2)
        return bool(json.loads(response).get("ok"))
    except (OSError, asyncio.TimeoutError, json.JSONDecodeError, ValueError):
        return False
    finally:
        if writer is not None:
            writer.close()
            with contextlib.suppress(OSError, RuntimeError):
                await writer.wait_closed()


async def _watch_server_owner(stop_event: asyncio.Event, port: int, token: str, interval: float = 5) -> None:
    """Stop orphaned FTP/stream workers after their owning server disappears."""
    missed_heartbeats = 0
    while not stop_event.is_set():
        if await _supervisor_lease_is_alive(port, token):
            missed_heartbeats = 0
        else:
            missed_heartbeats += 1
            if missed_heartbeats >= 3:
                logger.error(
                    "[NEBULA-SUPERVISOR] Processo servidor não responde ao lease; encerrando worker órfão."
                )
                stop_event.set()
                return

        await asyncio.sleep(interval)


async def setup_database_indexes(db) -> None:
    """Ensure required MongoDB indexes exist. Skips indexes already present."""
    files = db.files
    # The (parent, name) compound unique index already exists - do not recreate
    # Just ensure the non-unique supplementary indexes exist
    supplementary = [
        ([("type", 1), ("parent", 1)], {}),
        ([("obfuscated_id", 1)], {"sparse": True}),
        ([("parts.tg_message", 1)], {"sparse": True}),
    ]
    from pymongo.errors import OperationFailure
    for keys, kwargs in supplementary:
        try:
            await files.create_index(keys, background=True, **kwargs)
        except OperationFailure:
            pass  # index already exists with same or compatible spec
    await files.create_index([("queue_identity", 1)], unique=True, sparse=True, background=True)
    cursor = files.find(
        {
            "type": "file",
            "local_path": {"$type": "string", "$regex": r"\S"},
            "queue_identity": {"$exists": False},
        },
        {"_id": 1, "local_path": 1},
    ).batch_size(500)
    updates = []
    backfilled = 0
    async for doc in cursor:
        updates.append(UpdateOne(
            {"_id": doc["_id"], "queue_identity": {"$exists": False}},
            {"$set": {"queue_identity": queue_identity(doc["local_path"])}},
        ))
        if len(updates) == 500:
            result = await files.bulk_write(updates)
            backfilled += result.modified_count
            updates.clear()
    if updates:
        result = await files.bulk_write(updates)
        backfilled += result.modified_count
    if backfilled:
        logger.info("[NEBULA-MONGO] Identidade da fila preenchida em %s registros legados.", backfilled)
    logger.info("Índices MongoDB verificados.")


async def main():
    global UPLOAD_CHECKPOINT_JOURNAL
    try:
        api_id, api_hash, tokens = get_required_config()
    except RuntimeError as exc:
        logger.critical(str(exc))
        return 1
    # Sessions ficam em diretório gravável fora do Program Files
    _sessions_dir = Path(
        environ.get("SESSIONS_DIR",
            str(Path.home() / ".nebulaftp" / "sessions")
        )
    )
    _sessions_dir.mkdir(parents=True, exist_ok=True)
    _checkpoint_dir = Path(
        environ.get(
            "NEBULA_UPLOAD_CHECKPOINT_DIR",
            str(_sessions_dir / "upload-checkpoints"),
        )
    ).expanduser()
    try:
        _checkpoint_dir.mkdir(parents=True, exist_ok=True)
        UPLOAD_CHECKPOINT_JOURNAL = UploadCheckpointJournal(_checkpoint_dir)
    except OSError as exc:
        logger.critical(
            "Não foi possível iniciar o journal durável de upload Nebula em %s (%s). "
            "Upload desativado para evitar reenvio duplicado após resposta ambígua.",
            _checkpoint_dir,
            type(exc).__name__,
        )
        return 1
    bots = [
        Client(
            f"Nebula_Bot_{idx + 1}",
            api_id=api_id,
            api_hash=api_hash,
            bot_token=token,
            no_updates=True,
            workers=1,
            max_concurrent_transmissions=1,
            workdir=str(_sessions_dir),
        )
        for idx, token in enumerate(tokens)
    ]
    for bot, token in zip(bots, tokens, strict=True):
        bot._nebula_bot_token = token
    logger.info("🤖 Iniciando %s bot(s) em paralelo...", len(bots))
    BOT_START_TIMEOUT = 15  # segundos por bot (paralelo)

    async def _start_one(idx: int, bot):
        try:
            await asyncio.wait_for(bot.start(), timeout=BOT_START_TIMEOUT)
            return bot
        except FloodWait as exc:
            logger.warning("Bot #%s FloodWait %ss; ignorando.", idx, exc.value)
        except asyncio.TimeoutError:
            logger.warning(
                "Bot #%s timeout %ss ao conectar no Telegram; ignorando.", idx, BOT_START_TIMEOUT
            )
            with contextlib.suppress(Exception):
                await bot.stop()
        except Exception as exc:
            logger.warning("Bot #%s falhou ao iniciar (%s); ignorando.", idx, exc)
        return None

    results = await asyncio.gather(
        *[_start_one(idx, bot) for idx, bot in enumerate(bots, start=1)]
    )
    active_bots = [b for b in results if b is not None]
    bots = active_bots

    if not bots:
        logger.warning(
            "⚠️ Nenhum bot Telegram disponivel. FTP iniciara em modo degradado (sem upload para Telegram)."
        )
    else:
        logger.info("Bots ativos nesta execucao: %s de %s.", len(bots), len(tokens))

    # Modo degradado: sem bots, FTP funciona mas sem upload para Telegram
    if bots:
        materializer_bot = bots[0]
        upload_bots = bots[1:] or bots

        target_chat_id = await resolve_channel(materializer_bot)
        if not target_chat_id:
            logger.warning("Canal Telegram nao resolvido; continuando em modo degradado sem upload.")
            bots = []
            upload_bots = []
            target_chat_id = None
        else:
            confirm_bots = upload_bots if upload_bots is not bots else bots[1:]
            failed_confirm = await _confirm_upload_bots(
                confirm_bots,
                target_chat_id,
                first_index=2 if len(bots) > 1 else 1,
            )
            if failed_confirm:
                bots = [b for b in bots if b not in failed_confirm]
                upload_bots = bots[1:] or bots
                if bots:
                    logger.info(
                        "Bots confirmados no canal: %s de %s.",
                        len(bots), len(bots) + len(failed_confirm)
                    )
    else:
        materializer_bot = None
        upload_bots = []
        target_chat_id = None

    loop = asyncio.get_running_loop()
    mongo_client = None

    async def close_mongo_client():
        if mongo_client is not None:
            with contextlib.suppress(Exception):
                await mongo_client.close()

    try:
        mongo_uri = environ.get("MONGODB")
        mongo_database = environ.get("MONGO_DATABASE", "ftp")
        mongo_client = AsyncMongoClient(mongo_uri, w="majority")
        mongo = mongo_client[mongo_database]
        await setup_database_indexes(mongo)
    except asyncio.CancelledError:
        await close_mongo_client()
        await asyncio.gather(*(bot.stop() for bot in bots), return_exceptions=True)
        raise
    except Exception as e:
        logger.critical(f"❌ Erro DB: {e}")
        await close_mongo_client()
        for bot in bots:
            await bot.stop()
        return 1

    MongoDBPathIO.db = mongo; MongoDBPathIO.tg = bots
    try:
        tls_enabled = validate_ftp_security(
            FTP_SECURITY_MODE,
            TLS_CERTFILE,
            TLS_KEYFILE,
            TLS_REQUIRED,
        )
    except ValueError as exc:
        logger.critical("FTP security configuration failed: %s", exc)
        await close_mongo_client()
        for bot in bots:
            await bot.stop()
        return 1
    server = Server(
        MongoDBUserManager(mongo),
        MongoDBPathIO,
        passive_ports=PASSIVE_PORTS,
        security_mode=FTP_SECURITY_MODE,
    )
    http_stream_server = None
    if tls_enabled:
        try:
            tlscfg = server._build_ssl_context(TLS_CERTFILE, TLS_KEYFILE, TLS_REQUIRE_CLIENT_CERT)
            server.set_ssl_context(tlscfg)
            logger.info(
                "FTPS enabled: mode=%s require_client_cert=%s",
                FTP_SECURITY_MODE,
                TLS_REQUIRE_CLIENT_CERT,
            )
        except (FileNotFoundError, ssl.SSLError, OSError) as exc:
            logger.critical("TLS configuration failed; refusing plaintext fallback: %s", exc)
            await close_mongo_client()
            for bot in bots:
                await bot.stop()
            return 1
    else:
        logger.warning("FTPS disabled. Plain FTP must not be exposed beyond a trusted network.")

    host = environ.get("HOST", "0.0.0.0")
    port = int(environ.get("PORT", "2121"))
    try:
        await server.start(host, port)
    except OSError as exc:
        logger.critical("❌ Não foi possível abrir %s:%s. Feche outro NebulaFTP usando essa porta. Erro: %s", host, port, exc)
        await close_mongo_client()
        for bot in bots:
            await bot.stop()
        return 1
    logger.info(f"🚀 Nebula FTP (MonoBot) Rodando na porta {port}")
    try:
        http_stream_server = await start_http_stream_server(mongo, bots)
    except OSError as exc:
        logger.critical("HTTP Stream nao iniciou em %s:%s; envio cancelado para evitar startup parcial: %s", STREAM_HOST, STREAM_PORT, exc)
        try:
            await server.close()
        except Exception:
            logger.exception("Falha ao fechar FTP apos erro no HTTP Stream")
        await close_mongo_client()
        await asyncio.gather(*(bot.stop() for bot in bots), return_exceptions=True)
        return 1

    stop_event = asyncio.Event()
    background_tasks = [
        asyncio.create_task(garbage_collector(mongo)),
        asyncio.create_task(stats_reporter(mongo)),
        asyncio.create_task(staging_scanner(mongo, STAGING_DIRS)),
    ]
    lease_port = int(environ.get("NEBULA_CACHE_LEASE_PORT", "0") or "0")
    lease_token = environ.get("NEBULA_CACHE_LEASE_TOKEN", "")
    if lease_port > 0 and lease_token:
        background_tasks.append(
            asyncio.create_task(_watch_server_owner(stop_event, lease_port, lease_token))
        )
    folder_task = None
    # Initialize upload semaphore with correct bot count
    import os
    os.environ["BOT_COUNT"] = str(len(upload_bots))

    async def cleanup_failed_startup():
        stop_event.set()
        with contextlib.suppress(Exception):
            server.stop_accepting()
        if http_stream_server:
            with contextlib.suppress(Exception):
                http_stream_server.close()
            with contextlib.suppress(Exception):
                await http_stream_server.wait_closed()
        with contextlib.suppress(Exception):
            await server.close()
        for task in background_tasks:
            task.cancel()
        await asyncio.gather(*background_tasks, return_exceptions=True)
        with contextlib.suppress(Exception):
            await close_upload_sessions(bots)
        await close_mongo_client()
        await asyncio.gather(*(bot.stop() for bot in bots), return_exceptions=True)

    if STREAM_ONLY:
        logger.info("Modo somente streaming: feeder, fila e workers de upload desativados.")
    else:
        folder_task = asyncio.create_task(folder_watcher(mongo))
        background_tasks.append(folder_task)
        if upload_bots:
            try:
                await cleanup_strm_duplicate_records(mongo)
                await restore_pending_uploads(mongo)
            except asyncio.CancelledError:
                await cleanup_failed_startup()
                raise
            except Exception as exc:
                logger.critical("❌ Falha ao preparar a fila de upload; startup cancelado: %s", exc)
                await cleanup_failed_startup()
                return 1
            upload_worker_count = get_upload_worker_count(len(upload_bots))
            small_worker_count = get_small_upload_worker_count(len(upload_bots))
            logger.info(
                "Workers de upload ativos: %s grandes / %s pequenos "
                "(concorrencia maxima=%s partes, configurados: max_grandes=%s, max_pequenos=%s, bots=%s).",
                upload_worker_count,
                small_worker_count,
                UPLOAD_CONCURRENCY,
                LARGE_WORKERS_CONFIG,
                SMALL_WORKERS_CONFIG,
                len(upload_bots),
            )
            background_tasks.append(
                asyncio.create_task(
                    queued_mongo_scanner(mongo, max_workers=max(upload_worker_count * PART_WORKERS_PER_FILE, 30))
                )
            )
            for i in range(upload_worker_count):
                background_tasks.append(
                    asyncio.create_task(upload_worker_parallel(upload_bots, target_chat_id, mongo, i + 1))
                )
            for i in range(small_worker_count):
                background_tasks.append(
                    asyncio.create_task(upload_small_file_worker(upload_bots, target_chat_id, mongo, i + 1))
                )
        else:
            logger.warning("Fila de upload preservada no MongoDB; scanners e workers aguardam bots Telegram ativos.")

    ftp_server_task = asyncio.create_task(server.serve_forever())
    control_plane = None
    control_plane_startup_failed = False

    async def drain_and_stop():
        server.stop_accepting()
        if folder_task:
            folder_task.cancel()
        try:
            deadline = asyncio.get_running_loop().time() + CONTROL_DRAIN_TIMEOUT
            while asyncio.get_running_loop().time() < deadline:
                pending = await mongo.files.count_documents(
                    {"type": "file", "status": {"$in": ["queued", "staging", "uploading"]}}
                )
                if not server.connections and pending == 0 and UPLOAD_QUEUE.empty():
                    break
                await asyncio.sleep(0.5)
        except Exception as exc:
            logger.warning("Control drain status check failed: %s", exc)
        finally:
            stop_event.set()

    if CONTROL_ENABLED:
        try:
            feeder = FeederSupervisor(
                Path(__file__).resolve().parent / "tools" / "feed_ftp.py",
                source_roots=FEED_ALLOWED_ROOTS,
                destination_roots=FEED_ALLOWED_DESTINATIONS or FEED_ALLOWED_ROOTS,
                state_dir=FEED_STATE_DIR,
                stop_timeout=FEED_STOP_TIMEOUT,
            )

            async def control_status():
                try:
                    mongo_ready = bool((await mongo.command("ping")).get("ok"))
                except Exception:
                    mongo_ready = False
                return {
                    "mode": "stream-only" if STREAM_ONLY else "full",
                    "mongoDb": "connected" if mongo_ready else "unreachable",
                    "telegram": f"{len(bots)} bot(s) active",
                    "ftp": f"{len(server.connections)} connection(s)",
                    "streaming": "enabled" if http_stream_server is not None else "disabled",
                    "ftp_connections": len(server.connections),
                    "bots_active": len(bots),
                    "stream_enabled": http_stream_server is not None,
                }

            control_plane = ControlPlane(
                token=environ.get("CONTROL_TOKEN", ""),
                mongo=mongo,
                upload_queue=UPLOAD_QUEUE,
                drain_callback=drain_and_stop,
                status_provider=control_status,
                feeder=feeder,
                mongo_uri=mongo_uri,
                database=mongo_database,
                source_roots=FEED_ALLOWED_ROOTS,
                output_roots=STRM_OUTPUT_ROOTS,
                disconnect_user=server.disconnect_user,
                prune_ttl=PRUNE_PREVIEW_TTL,
            )
            await control_plane.start(CONTROL_HOST, CONTROL_PORT)
            control_plane.set_ready(True)
            logger.info("Control plane v1 listening on %s:%s", CONTROL_HOST, control_plane.bound_port)
        except (OSError, ValueError) as exc:
            logger.critical("Control plane configuration failed: %s", exc)
            control_plane_startup_failed = True
            stop_event.set()
    try:
        loop.add_signal_handler(signal.SIGINT, stop_event.set)
        loop.add_signal_handler(signal.SIGTERM, stop_event.set)
    except NotImplementedError:
        logger.info("Signal handlers unavailable on this platform; use Ctrl+C to stop.")

    stop_task = asyncio.create_task(stop_event.wait())
    try:
        done, _pending = await asyncio.wait({stop_task, ftp_server_task}, return_when=asyncio.FIRST_COMPLETED)
        if ftp_server_task in done:
            if control_plane and control_plane.draining:
                await stop_task
                return 0
            exc = ftp_server_task.exception()
            if exc:
                logger.critical("❌ Servidor FTP parou com erro: %s", exc)
                return 1
    except asyncio.CancelledError:
        pass
    finally:
        stop_task.cancel()
        logger.info("⏳ Shutdown...")
        if control_plane:
            try:
                await control_plane.close()
            except Exception as exc:
                logger.warning("control plane shutdown failed (%s)", type(exc).__name__)
        try:
            await asyncio.wait_for(UPLOAD_QUEUE.join(), timeout=30)
        except (TimeoutError, RuntimeError) as exc:
            logger.warning("shutdown drain incomplete: %s", exc)
        if http_stream_server:
            http_stream_server.close()
            await http_stream_server.wait_closed()
        await server.close()
        for task in background_tasks:
            task.cancel()
        await asyncio.gather(*background_tasks, return_exceptions=True)
        await close_upload_sessions(bots)
        await close_mongo_client()
        for bot in bots:
            await bot.stop()
        logger.info("👋 Desligado.")
    return 1 if control_plane_startup_failed else 0

async def _confirm_upload_bots(bots, target_chat_id, first_index=1):
    """Validate channel access concurrently without flooding Telegram at startup."""
    failed = []
    concurrency = asyncio.Semaphore(min(8, max(1, len(bots))))

    async def _confirm(index, bot):
        try:
            async with concurrency:
                await asyncio.wait_for(bot.get_chat(target_chat_id), timeout=20)
            logger.info("Bot #%s confirmado no canal.", index)
        except Exception as exc:
            logger.warning(
                "Bot #%s sem acesso ao canal (%s); removendo da lista de upload.",
                index,
                exc,
            )
            failed.append(bot)

    await asyncio.gather(
        *(_confirm(first_index + offset, bot) for offset, bot in enumerate(bots))
    )
    return failed


if __name__ == "__main__":
    exit_code = 0
    try:
        exit_code = asyncio.run(main()) or 0
    except (KeyboardInterrupt, SystemExit):
        pass
    except Exception:
        exit_code = 1
        logger.exception("Falha inesperada ao iniciar o NebulaFTP")
    if exit_code and os.name == "nt" and environ.get("NEBULA_PAUSE_ON_EXIT", "1").lower() not in ("0", "false", "no"):
        with contextlib.suppress(EOFError, OSError):
            input("Erro ao iniciar. Pressione Enter para fechar...")
    raise SystemExit(exit_code)
