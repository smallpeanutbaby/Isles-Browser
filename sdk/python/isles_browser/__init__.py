"""Zero-dependency Python client for the Isles Browser local Automation API."""

from .client import IslesApiError, IslesClient, read_discovery_file, resolve_default_data_directory

__all__ = [
    "IslesApiError",
    "IslesClient",
    "read_discovery_file",
    "resolve_default_data_directory",
]
