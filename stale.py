def remove_stale():
    """Delete database copies left by a sudden restart of the server. Call only while holding the test lease."""
    import signal
    for path in Path("/var/tmp").glob("drako-replay-*"):
        try:
            if path.is_symlink() or path.stat().st_uid!=os.geteuid():continue
            pid=path/"db/postmaster.pid"
            if pid.exists():
                number=int(pid.read_text().split()[0])
                if os.path.samefile("/proc/%d/cwd"%number,path/"db"):
                    os.kill(number,signal.SIGQUIT)
                    time.sleep(2)
        except (OSError,ValueError,IndexError):pass
        shutil.rmtree(path,ignore_errors=True)
