COPIES="/tmp"  # Emptied by the system at every start, see clears_copies().
COPY_PREFIX="drako-replay-"

def stale_copies():
    """Folders of this account only, never links."""
    import stat
    for path in Path(COPIES).glob(COPY_PREFIX+"*"):
        try:info=path.lstat()
        except OSError:continue
        if stat.S_ISDIR(info.st_mode) and info.st_uid==os.geteuid():yield path

def remove_stale():
    """Delete database copies left by a sudden restart of the server. Call only while holding the test lease."""
    import signal
    for path in stale_copies():
        try:
            pid=path/"db/postmaster.pid"
            if pid.exists():
                number=int(pid.read_text().split()[0])
                if os.path.samefile("/proc/%d/cwd"%number,path/"db"):
                    os.kill(number,signal.SIGQUIT)
                    time.sleep(2)
        except (OSError,ValueError,IndexError):pass
        shutil.rmtree(path,ignore_errors=True)
