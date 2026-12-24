namespace CamraClient;

/// <summary>From the facts of a dump to a probable cause, with fixed rules: free, on this PC, and never surer than the facts.</summary>
public static class CrashCauses
{
    // stop code -> name given by Microsoft (bugcodes.h), family of causes, and which parameter holds the address of the code at fault (0 = none)
    static readonly Dictionary<uint, (string Name, string Family, int Param)> Stops = new()
    {
        [0x0A] = ("IRQL_NOT_LESS_OR_EQUAL", "driver", 4), [0xD1] = ("DRIVER_IRQL_NOT_LESS_OR_EQUAL", "driver", 4), [0x1E] = ("KMODE_EXCEPTION_NOT_HANDLED", "driver", 2),
        [0x3B] = ("SYSTEM_SERVICE_EXCEPTION", "driver", 2), [0x7E] = ("SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", "driver", 2), [0x8E] = ("KERNEL_MODE_EXCEPTION_NOT_HANDLED", "driver", 2),
        [0x50] = ("PAGE_FAULT_IN_NONPAGED_AREA", "driver", 3), [0xCE] = ("DRIVER_UNLOADED_WITHOUT_CANCELLING_PENDING_OPERATIONS", "driver", 3), [0xCB] = ("DRIVER_LEFT_LOCKED_PAGES_IN_PROCESS", "driver", 1),
        [0xD5] = ("DRIVER_PAGE_FAULT_IN_FREED_SPECIAL_POOL", "driver", 3), [0xBE] = ("ATTEMPTED_WRITE_TO_READONLY_MEMORY", "driver", 0), [0xFC] = ("ATTEMPTED_EXECUTE_OF_NOEXECUTE_MEMORY", "driver", 0),
        [0x7F] = ("UNEXPECTED_KERNEL_MODE_TRAP", "driver", 0), [0xB8] = ("ATTEMPTED_SWITCH_FROM_DPC", "driver", 0), [0xF7] = ("DRIVER_OVERRAN_STACK_BUFFER", "driver", 0),
        [0x10D] = ("WDF_VIOLATION", "driver", 0), [0x139] = ("KERNEL_SECURITY_CHECK_FAILURE", "driver", 0), [0x4A] = ("IRQL_GT_ZERO_AT_SYSTEM_SERVICE", "driver", 1), [0x44] = ("MULTIPLE_IRP_COMPLETE_REQUESTS", "driver", 0),
        [0xC4] = ("DRIVER_VERIFIER_DETECTED_VIOLATION", "verifier", 0), [0xC9] = ("DRIVER_VERIFIER_IOMANAGER_VIOLATION", "verifier", 0), [0xE6] = ("DRIVER_VERIFIER_DMA_VIOLATION", "verifier", 0),
        [0xC1] = ("SPECIAL_POOL_DETECTED_MEMORY_CORRUPTION", "verifier", 0), [0xD6] = ("DRIVER_PAGE_FAULT_BEYOND_END_OF_ALLOCATION", "verifier", 3), [0xC6] = ("DRIVER_CAUGHT_MODIFYING_FREED_POOL", "verifier", 0),
        [0x1A] = ("MEMORY_MANAGEMENT", "memory", 0), [0x4E] = ("PFN_LIST_CORRUPT", "memory", 0), [0x19] = ("BAD_POOL_HEADER", "memory", 0), [0xC2] = ("BAD_POOL_CALLER", "memory", 0), [0xC5] = ("DRIVER_CORRUPTED_EXPOOL", "memory", 4),
        [0x13A] = ("KERNEL_MODE_HEAP_CORRUPTION", "memory", 0), [0x109] = ("CRITICAL_STRUCTURE_CORRUPTION", "memory", 0), [0x12B] = ("FAULTY_HARDWARE_CORRUPTED_PAGE", "memory", 0), [0x12E] = ("INVALID_MDL_RANGE", "memory", 0),
        [0x116] = ("VIDEO_TDR_FAILURE", "gpu", 2), [0x117] = ("VIDEO_TDR_TIMEOUT_DETECTED", "gpu", 2), [0x119] = ("VIDEO_SCHEDULER_INTERNAL_ERROR", "gpu", 0), [0x10E] = ("VIDEO_MEMORY_MANAGEMENT_INTERNAL", "gpu", 0),
        [0x113] = ("VIDEO_DXGKRNL_FATAL_ERROR", "gpu", 0), [0xEA] = ("THREAD_STUCK_IN_DEVICE_DRIVER", "gpu", 0), [0x141] = ("VIDEO_ENGINE_TIMEOUT_DETECTED", "gpu", 2), [0x193] = ("VIDEO_DXGKRNL_LIVEDUMP", "gpu", 0),
        [0x124] = ("WHEA_UNCORRECTABLE_ERROR", "hardware", 0), [0x9C] = ("MACHINE_CHECK_EXCEPTION", "hardware", 0), [0x101] = ("CLOCK_WATCHDOG_TIMEOUT", "hardware", 0), [0x80] = ("NMI_HARDWARE_FAILURE", "hardware", 0),
        [0x7A] = ("KERNEL_DATA_INPAGE_ERROR", "disk", 0), [0x77] = ("KERNEL_STACK_INPAGE_ERROR", "disk", 0), [0x24] = ("NTFS_FILE_SYSTEM", "disk", 0), [0x7B] = ("INACCESSIBLE_BOOT_DEVICE", "disk", 0),
        [0xED] = ("UNMOUNTABLE_BOOT_VOLUME", "disk", 0), [0x154] = ("UNEXPECTED_STORE_EXCEPTION", "disk", 0),
        [0x9F] = ("DRIVER_POWER_STATE_FAILURE", "power", 0), [0xA0] = ("INTERNAL_POWER_ERROR", "power", 0), [0x14F] = ("PDC_WATCHDOG_TIMEOUT", "power", 0),
        [0xEF] = ("CRITICAL_PROCESS_DIED", "process", 0), [0xF4] = ("CRITICAL_OBJECT_TERMINATION", "process", 0), [0xC000021A] = ("WINLOGON_FATAL_ERROR", "process", 0),
        [0x133] = ("DPC_WATCHDOG_VIOLATION", "watchdog", 0), [0x1D3] = ("WIN32K_POWER_WATCHDOG_TIMEOUT", "watchdog", 0),
        [0xE2] = ("MANUALLY_INITIATED_CRASH", "manual", 0), [0xDEADDEAD] = ("MANUALLY_INITIATED_CRASH1", "manual", 0), [0x161] = ("LIVE_SYSTEM_DUMP", "manual", 0),
    };

    static readonly Dictionary<uint, (string Name, string Family)> Exceptions = new()
    {
        [0xC0000005] = ("ACCESS_VIOLATION", "access"), [0xC0000006] = ("IN_PAGE_ERROR", "p-disk"), [0xC00000FD] = ("STACK_OVERFLOW", "overflow"), [0xC0000374] = ("HEAP_CORRUPTION", "heap"),
        [0xC0000409] = ("STACK_BUFFER_OVERRUN / FAIL_FAST", "failfast"), [0xC0000094] = ("INTEGER_DIVIDE_BY_ZERO", "zero"), [0xC000001D] = ("ILLEGAL_INSTRUCTION", "illegal"), [0xC0000017] = ("NO_MEMORY", "ram"),
        [0xC0000135] = ("DLL_NOT_FOUND", "dll"), [0xC0000142] = ("DLL_INIT_FAILED", "dll"), [0xE06D7363] = ("Exception C++", "uncaught"), [0xE0434352] = ("Exception .NET", "uncaught"),
        [0x80000003] = ("BREAKPOINT", "breakpoint"), [0xC0000420] = ("ASSERTION_FAILURE", "breakpoint"), [0x40000015] = ("FATAL_APP_EXIT", "uncaught"),
    };

    static readonly (string Start, string Product)[] Known =
    [
        ("nvlddmkm", "NVIDIA"), ("nvhda", "NVIDIA"), ("nvvad", "NVIDIA"), ("amdkmdag", "AMD"), ("atikmdag", "AMD"), ("atikmpag", "AMD"),
        ("amdppm", "AMD"), ("amdryzenmaster", "AMD Ryzen Master"), ("amdgpio", "AMD"), ("amdpsp", "AMD"), ("amdfendr", "AMD"), ("igdkmd", "Intel"), ("igfx", "Intel"),
        ("rt640", "Realtek"), ("rt68cx", "Realtek"), ("rtwlan", "Realtek"), ("rtw", "Realtek"), ("rtkvhd", "Realtek"), ("rtkbt", "Realtek"), ("netwtw", "Intel"), ("ibtusb", "Intel"),
        ("e1d", "Intel"), ("e2f", "Intel"), ("mtkwl", "MediaTek"), ("mtkbt", "MediaTek"), ("athw", "Qualcomm"), ("qcwlan", "Qualcomm"), ("killer", "Killer"), ("iastor", "Intel"),
        ("secnvme", "Samsung"), ("corsair", "Corsair iCUE"), ("razer", "Razer"), ("rz", "Razer"), ("logi", "Logitech"), ("lgh", "Logitech"), ("steelseries", "SteelSeries"), ("rtcore64", "MSI Afterburner"), ("nahimic", "Nahimic"),
        ("vmx86", "VMware"), ("vmci", "VMware"), ("vbox", "VirtualBox"), ("vgk", "Riot Vanguard"), ("easyanticheat", "Easy Anti-Cheat"), ("bedaisy", "BattlEye"), ("faceit", "FACEIT"), ("aswsp", "Avast"), ("asw", "Avast"), ("avg", "AVG"),
        ("mbam", "Malwarebytes"), ("klif", "Kaspersky"), ("bdservicehost", "Bitdefender"), ("trufos", "Bitdefender"), ("eamonm", "ESET"), ("epfw", "ESET"), ("symefa", "Norton"), ("csagent", "CrowdStrike"), ("sentinel", "SentinelOne"),
        ("tap0901", "VPN (TAP)"), ("wintun", "VPN (Wintun)"), ("wireguard", "WireGuard"), ("nordlwf", "NordVPN"), ("winring0", "WinRing0"), ("cpuz", "CPU-Z"), ("asio", "ASUS"), ("asus", "ASUS"), ("gdrv", "Gigabyte"), ("voicemeeter", "Voicemeeter"), ("vbaudio", "VB-Audio"),
    ];

    static readonly string[] Graphics = ["nvlddmkm", "amdkmdag", "atikmdag", "igdkmd"];

    // the drivers that come with Windows: they show up on every stack, and are seldom the culprit
    static readonly HashSet<string> WindowsDrivers = new((
        "ntoskrnl ntkrnlmp ntkrnlpa ntkrla57 hal halmacpi mcupdate_genuineintel mcupdate_authenticamd ci clfs tm pshed bootvid cmimcext cng wdf01000 wdfldr wpprecorder sleepstudyhelper acpiex msseccore sgrmagent acpi wmilib intelpep windowstrustedrt " +
        "windowstrustedrtproxy pcw msisadrv pci vdrvroot pdc cea partmgr spaceport volmgr volmgrx mountmgr storahci storport stornvme ehstorclass fileinfo wof ntfs fs_rec ksecdd ksecpkg ndis netio tcpip fwpkclnt wfplwfs fvevol volume volsnap rdyboost mup iorate disk classpnp " +
        "crashdmp cdrom filecrypt tbs null beep dxgkrnl watchdog basicdisplay basicrender npfs msfs cimfs tdx tdi netbt afunix afd vwififlt pacer ndiscap netbios vfpext rdbss csc nsiproxy npsvctrig mssmbios gpuenergydrv dfsc fastfat bam ahcache compositebus kdnic umbus " +
        "usbxhci ucx01000 usbhub3 usbd usbccgp usbhub usbehci usbport usbstor hidusb hidclass hidparse kbdhid kbdclass mouhid mouclass i8042prt hdaudbus hdaudio portcls drmk ks ksthunk serial serenum intelppm amdppm processr wmiacpi acpipagr uefi ndisvirtualbus swenum rdpbus " +
        "win32k win32kbase win32kfull cdd dxgmms1 dxgmms2 monitor luafv wcifs cldflt storqosflt bindflt lltdio mslldp rspndr wanarp ndisuio nwifi ndproxy http bowser mpsdrv mrxsmb mrxsmb20 mrxsmb10 srvnet srv2 srv peauth tcpipreg rassstp ndistapi ndiswan rasl2tp agilevpn raspptp raspppoe " +
        "condrv mmcss vhdmp vmbus vmbusr vmstorfl storvsc hvservice hvsocket winhv winhvr vid vmswitch bthport bthusb bthenum rfcomm bthpan bthhfenum bthlenum microsoft.bluetooth.legacy.leenumerator wdfilter wdnisdrv wdboot fltmgr applockerfltr verifier vfdriver verifierext ksecdd msrpc werkernel symcrypt " +
        "tunnel wdiwifi vwifibus vwifimp usbaudio usbaudio2 usbvideo usbser dump_dumpfve dump_storport dump_stornvme dump_diskdump dump_storahci kdcom kd kdnet kdstub hidi2c spbcx gpioclx0101 msgpioclx msgpiowin32 dam crypto terminput ucmcx ucmucsicx ucmucsiacpiclient tpm rdpdr rdpvideominiport qwavedrv exfat refs refsv1 udfs cdfs wudfrd wudfpf buttonconverter " +
        "microsoft.windows.gaming.input xboxgip xinputhid devauthe hvcrash vmgid prjflt pcip vkrnlintvsp winnat ndu mstee mskssrv mspclock mspqm " +
        "symcryptk winaccel clipsp ntosext globmerger prm lxss lxcore intelpmt amdwps sacdrv isapnp vmbkmcl sdbus nvraid vpci qevbda bxvbda evbd0a evbda pciide pciidex intelide pcmcia urscx01000 3ware amdsata amdxata amdsbs arcsas " +
        "itsas35i lsi_sas lsi_sas2i lsi_sas3i megasas2i megasas35i megasr mpi3drvi mvumis nvstor percsas2i percsas3i pvscsii sisraid2 stexstor sisraid4 vsmraid vstxraid atapi ataport bfadi bfadfcoei elxfcoe elxstor qeois ql2300i ql40xx2i qlfcoei " +
        "p9rdr ksld wpdupfltr ktllogger leaslayr l1vhlwf kmpdc uiomap hwpolicy mcupdate cht4sx64 applessd adp80xx hpsamd smartsamd nvdimm ehstortcgdrv urschipidea fse kerb3961kernel vmsproxy vmsproxyhnic bttflt uaspstor storufs " +
        "sdstor scmbus sbp2port qefcoe pmem nvmedisk genpass dtrace bxois bxfcoe hvsocketcontrol vmbkmclr dmvsc vmbushid hyperkbd hypervideo vmgencounter vpcivsp storvsp dump_dumpstorport win32kbase_rs bfs unionfs netvsc mqac mlx5"
        ).Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);

    static readonly HashSet<string> WindowsDlls = new((
        "ntdll kernel32 kernelbase user32 win32u gdi32 gdi32full gdiplus advapi32 sechost rpcrt4 msvcrt msvcp_win ucrtbase ucrtbased combase ole32 oleaut32 shell32 shlwapi shcore ws2_32 mswsock crypt32 cryptbase cryptsp cryptnet bcrypt bcryptprimitives ncrypt rsaenh imm32 msctf uxtheme dwmapi dwrite d2d1 d3d9 d3d10 d3d10warp d3d11 d3d12 d3d12core dxgi dxcore dcomp " +
        "wow64 wow64win wow64cpu wow64base clbcatq version winmm winhttp wininet urlmon iertutil iphlpapi dnsapi nsi setupapi cfgmgr32 devobj wintrust comctl32 comdlg32 propsys powrprof umpdc profapi userenv dbghelp dbgcore dbgeng faultrep wer windows.storage kernel.appcore coremessaging coreuicomponents ntmarta wintypes textshaping textinputframework twinapi.appcore " +
        "mmdevapi audioses avrt hid xinput1_4 dinput8 mfplat mfcore mf wldp wtsapi32 winsta sspicli secur32 netapi32 netutils srvcli samcli psapi apphelp aclayers acgenral normaliz msasn1 gpapi sfc sfc_os rasapi32 rasman mscoree conhost vcruntime140 vcruntime140_1 vcruntime140d vcruntime140_1d msvcp140 msvcp140d oleacc tabtip amsi edputil"
        ).Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);

    static string Stem(string file) => file.Contains('.') ? file[..file.LastIndexOf('.')] : file;
    public static bool IsWindowsDriver(string file) => WindowsDrivers.Contains(Stem(file));
    public static bool IsWindowsDll(string file) => WindowsDlls.Contains(Stem(file)) || file.StartsWith("api-ms-", StringComparison.OrdinalIgnoreCase) || file.StartsWith("ext-ms-", StringComparison.OrdinalIgnoreCase);
    public static string Product(string file) => IsWindowsDriver(file) ? "" : Known.FirstOrDefault(k => file.StartsWith(k.Start, StringComparison.OrdinalIgnoreCase)).Product ?? "";

    public static void Judge(Dump d)
    {
        if (d.Kernel) JudgeStop(d); else JudgeProgram(d);
    }

    static void JudgeStop(Dump d)
    {
        // the same stops with the "live" or "_M" bits set
        if (!Stops.TryGetValue(d.Code, out var stop) && !Stops.TryGetValue(d.Code & 0xFFFFFFF, out stop)) stop = ("", "other", 0);
        d.Name = stop.Name;
        d.Category = stop.Family;

        // whose code was running? From the surest sign to the weakest
        var seen = d.Suspect; // named by Windows itself (BrokenDriver)
        d.Suspect = "";
        ulong Param(int i) => i is > 0 and <= 4 && ulong.TryParse(d.Params[i - 1][2..], System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : 0;
        string Added(string? name) => name is { Length: > 0 } && !IsWindowsDriver(name) ? name : "";
        var at = d.ModuleAt(Param(stop.Param)) ?? d.ModuleAt(d.Fault);
        if (at == null && d.Registers.Count > 0) at = d.ModuleAt(d.Registers[0].Value);
        d.FaultWhere = at?.Name ?? "";
        if (stop.Family is not ("hardware" or "manual" or "process" or "disk"))
        {
            if (Added(seen) != "") (d.Suspect, d.Confidence) = (seen, "high");
            else if (Added(at?.Name) != "") (d.Suspect, d.Confidence) = (at!.Name, "high");
            else if (d.Stack.Select(x => Added(x.Where[..x.Where.LastIndexOf('+')])).FirstOrDefault(n => n != "") is { } n) (d.Suspect, d.Confidence) = (n, stop.Family == "memory" ? "low" : "medium");
            else if (stop.Family == "gpu" && d.Modules.FirstOrDefault(m => Graphics.Any(x => m.Name.StartsWith(x, StringComparison.OrdinalIgnoreCase))) is { } g) (d.Suspect, d.Confidence) = (g.Name, "medium");
        }
        else d.Confidence = stop.Family is "hardware" or "manual" ? "high" : "medium";
        d.Product = Product(d.Suspect);
        var who = d.Product == "" ? d.Suspect : $"{d.Suspect} ({d.Product})";

        if (d.Suspect != "" && d.Confidence == "high") d.Cause = new("Le driver {X} a provoqué ce crash.", who);
        else if (d.Suspect != "" && d.Confidence == "medium") d.Cause = new("Le driver {X} est la piste la plus probable.", who);
        else d.Cause = new(stop.Family switch
        {
            "driver" => "Un driver a utilisé une zone de mémoire interdite, mais ce fichier ne dit pas lequel.",
            "verifier" => "Driver Verifier a surpris un driver en faute, mais ce fichier ne dit pas lequel.",
            "memory" => "La mémoire a été abîmée : barrette instable, overclocking (XMP, EXPO) ou driver.",
            "gpu" => "La carte graphique ou son driver ne répondait plus.",
            "hardware" => "Le matériel a signalé une erreur grave : processeur, mémoire, tension ou température.",
            "disk" => "Windows n'a pas pu lire le disque correctement.",
            "power" => "Un appareil ou son driver a bloqué la mise en veille ou le réveil.",
            "process" => "Un programme vital de Windows s'est arrêté.",
            "watchdog" => "Un driver a bloqué le processeur trop longtemps.",
            "manual" => "Ce n'est pas une panne : ce fichier a été demandé volontairement.",
            _ => "Ce code d'arrêt ne suffit pas pour désigner une cause.",
        });

        void Say(string text, params string[] args) => d.Advice.Add(new(text, args));
        if (d.Suspect != "" && d.Confidence != "low")
        {
            Say("Mets à jour ce driver depuis le site de son fabricant. Si le crash est apparu après une mise à jour, reviens à la version d'avant.");
            if (d.Product == "") Say("Si tu ne connais pas ce fichier, cherche le logiciel qui l'a installé et désinstalle-le pour essayer.");
        }
        switch (stop.Family)
        {
            case "memory": case "driver" when d.Suspect == "":
                Say("Remets la mémoire et le processeur aux réglages d'origine du BIOS (sans XMP, EXPO ni overclocking) pour voir si le crash revient.");
                Say("Teste la mémoire avec le Diagnostic de mémoire Windows ou MemTest86.");
                break;
            case "gpu": Say("Enlève l'overclocking de la carte graphique, puis surveille sa température et ses câbles d'alimentation."); break;
            case "hardware":
                Say("Remets la mémoire et le processeur aux réglages d'origine du BIOS (sans XMP, EXPO ni overclocking) pour voir si le crash revient.");
                Say("Surveille les températures, et mets à jour le BIOS de la carte mère.");
                break;
            case "disk":
                Say("Sauvegarde tes fichiers importants dès maintenant, puis vérifie la santé du disque (SMART) et ses câbles.");
                Say("Vérifie le disque avec la commande : {X}", "chkdsk C: /scan");
                break;
            case "power": case "watchdog": Say("Mets à jour les drivers du chipset, du réseau et du stockage, puis le BIOS."); break;
            case "process": Say("Répare Windows avec les commandes : {X}", "DISM /Online /Cleanup-Image /RestoreHealth, sfc /scannow"); break;
            case "verifier": Say("Pour arrêter Driver Verifier : {X} dans un terminal administrateur, puis redémarre.", "verifier /reset"); break;
        }
        if (d.Partial) Say("Ce type de fichier ne donne pas la liste des drivers. WinDbg peut l'analyser en entier, ou choisis un fichier du dossier {X}.", @"C:\Windows\Minidump");
        else if (stop.Family != "manual") Say("Compare avec d'autres crashs : un même driver plusieurs fois confirme la piste, des causes différentes à chaque fois pointent plutôt le matériel.");
    }

    static void JudgeProgram(Dump d)
    {
        if (!Exceptions.TryGetValue(d.Code, out var ex)) ex = ("", d.Code == 0 ? "none" : "p-other");
        d.Name = ex.Name;
        d.Category = ex.Family;
        var at = d.ModuleAt(d.Fault);
        d.FaultWhere = at?.Name ?? "";
        void Say(string text, params string[] args) => d.Advice.Add(new(text, args));
        if (ex.Family == "none")
        {
            d.Confidence = "high";
            d.Cause = new("Ce fichier montre {X} en marche, sans crash.", d.Process);
            return;
        }
        if (at != null && !IsWindowsDll(at.Name)) (d.Suspect, d.Confidence) = (at.Name, "high");
        else if (d.Stack.Select(x => x.Where[..x.Where.LastIndexOf('+')]).FirstOrDefault(n => !IsWindowsDll(n)) is { } n) (d.Suspect, d.Confidence) = (n, "medium");
        d.Product = Product(d.Suspect);
        var who = d.Suspect == "" ? d.Process : d.Suspect;
        ulong Param(int i) => d.Params.Count > i && ulong.TryParse(d.Params[i][2..], System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : 0;
        d.Cause = ex.Family switch
        {
            "access" when Param(0) == 8 => new("{X} a sauté vers une adresse qui ne contient pas de code.", who),
            "access" when d.Params.Count > 1 && Param(1) < 0x10000 => new("{X} a utilisé un pointeur vide (null).", who),
            "access" => new(Param(0) == 1 ? "{X} a écrit à une adresse interdite." : "{X} a lu une adresse interdite.", who),
            "heap" => new("La mémoire de {X} était déjà abîmée : débordement de tampon ou bloc libéré deux fois.", d.Process),
            "overflow" => new("{X} a rempli toute sa pile, le plus souvent par une récursion sans fin.", who),
            "failfast" => new("{X} s'est arrêté de lui-même après avoir détecté une incohérence.", who),
            "uncaught" => new("{X} n'a pas géré une exception.", who),
            "zero" => new("{X} a divisé par zéro.", who),
            "illegal" => new("{X} a exécuté une instruction que ce processeur refuse.", who),
            "breakpoint" => new("{X} s'est arrêté sur un point d'arrêt ou une vérification du programme.", who),
            "dll" => new("Une DLL nécessaire à {X} manque ou n'a pas démarré.", d.Process),
            "ram" => new("{X} n'a plus trouvé de mémoire libre.", d.Process),
            "p-disk" => new("Windows n'a pas pu lire un fichier utilisé par {X} : disque, clé USB ou réseau.", d.Process),
            _ => new("{X} s'est arrêté sur une erreur non répertoriée.", who),
        };
        if (d.Suspect != "" && !d.Suspect.Equals(d.Process, StringComparison.OrdinalIgnoreCase)) Say("{X} n'est pas le programme lui-même : mets à jour ou enlève le logiciel qui l'ajoute (overlay, plugin, driver).", d.Suspect);
        if (ex.Family == "heap") Say("C'est ton programme ? Relance-le avec AddressSanitizer (/fsanitize=address) : il montre la première écriture fautive.");
        else Say("C'est ton programme ? Garde son fichier .pdb : WinDbg donne alors la fonction et la ligne exactes.");
        Say("Ce n'est pas ton programme ? Mets-le à jour, puis envoie ce fichier à son éditeur.");
    }
}
