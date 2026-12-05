using System;
using System.Collections;
using System.IO;
using System.Reflection;

namespace EmbyNoShare
{
    /// <summary>Grabaciones DVR por usuario (parche dvr-owner y siguientes). Todo por reflexión, sin tipos de Emby,
    /// para que el parcheador pueda copiar estos métodos dentro de Emby.LiveTV.dll y para que valga entre versiones.
    /// El dueño de una grabación se guarda en TimerInfo.ProviderIds["OwnerUserId"] (ProviderIds se serializa con el
    /// timer, así que sobrevive a los reinicios y no cambia el esquema de la base de datos del DVR).</summary>
    public static class DvrCode
    {
        /// <summary>Identidad del usuario para el DVR: su nombre (el usuario no lo cambia, y así la carpeta de
        /// grabaciones es «Grabaciones/&lt;nombre&gt;»). Si no se puede leer el nombre, cae al Id como respaldo.</summary>
        public static string GetUserId(object user)
        {
            if (user == null)
                return null;
            try
            {
                Type t = user.GetType();
                PropertyInfo p = t.GetProperty("Name");
                object v = p != null ? p.GetValue(user) : null;
                if (v != null)
                {
                    string s = v.ToString();
                    if (!string.IsNullOrEmpty(s))
                        return s;
                }
                p = t.GetProperty("Id");
                v = p != null ? p.GetValue(user) : null;
                if (v != null)
                {
                    string s = v.ToString();
                    if (!string.IsNullOrEmpty(s) && s != Guid.Empty.ToString() && s != "0")
                        return s;
                }
                Trace("GetUserId", user == null ? "user=null" : "sin nombre ni id");
            }
            catch (Exception e)
            {
                Trace("GetUserId", "excepcion: " + e.Message);
            }
            return null;
        }

        /// <summary>Traza de diagnóstico a un fichero, solo si está puesta la variable EMBY_DVR_DEBUG (su valor es la
        /// ruta del fichero). Sin la variable no hace nada. Para localizar por dónde se pierde el dueño en pruebas.</summary>
        public static void Trace(string tag, string msg)
        {
            try
            {
                string path = Environment.GetEnvironmentVariable("EMBY_DVR_DEBUG");
                if (string.IsNullOrEmpty(path))
                    return;
                File.AppendAllText(path, DateTime.UtcNow.ToString("HH:mm:ss.fff") + " " + tag + ": " + (msg ?? "<null>") + "\n");
            }
            catch (Exception)
            {
            }
        }

        static IDictionary Providers(object timer)
        {
            if (timer == null)
                return null;
            PropertyInfo p = timer.GetType().GetProperty("ProviderIds");
            return p != null ? p.GetValue(timer) as IDictionary : null;
        }

        /// <summary>Marca el dueño del timer si aún no tiene (no pisa un dueño ya puesto).</summary>
        public static void SetOwnerId(object timer, string ownerId)
        {
            IDictionary d = Providers(timer);
            Trace("SetOwnerId", "owner=" + (ownerId ?? "null") + " providers=" + (d == null ? "null" : "ok"));
            if (ownerId == null)
                return;
            try
            {
                if (d != null && !d.Contains("OwnerUserId"))
                    d["OwnerUserId"] = ownerId;
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Estampa el dueño en un ProviderIds PROPIO del timer (clona el actual en uno nuevo del mismo tipo y
        /// le añade OwnerUserId), para que no se comparta con el del programa (CopyProgramInfoToTimerInfo hace
        /// timer.ProviderIds = programa.ProviderIds). Se llama justo antes de guardar, tras la copia del programa.</summary>
        public static void SetOwnerFresh(object timer, string ownerId)
        {
            Trace("SetOwnerFresh", "owner=" + (ownerId ?? "null"));
            if (ownerId == null || timer == null)
                return;
            try
            {
                PropertyInfo prop = timer.GetType().GetProperty("ProviderIds");
                if (prop == null)
                    return;
                object current = prop.GetValue(timer);
                Type dictType = current != null ? current.GetType() : prop.PropertyType;
                IDictionary fresh = Activator.CreateInstance(dictType) as IDictionary;
                if (fresh == null)
                    return;
                if (current is IDictionary cur)
                    foreach (DictionaryEntry e in cur)
                        fresh[e.Key] = e.Value;
                fresh["OwnerUserId"] = ownerId;
                prop.SetValue(timer, fresh);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Elige el dueño: si hay petición de un usuario (context no vacío, p.ej. CreateTimer de una persona)
        /// gana SIEMPRE; si no (refresco de guía, disparo de grabación: context nulo) se conserva el dueño guardado.
        /// Evita que, al reutilizar Emby un registro de timer cancelado del mismo programa, el timer nuevo herede el
        /// dueño del anterior en vez del usuario que lo pide ahora.</summary>
        public static string PickOwner(string stored, string context)
        {
            return string.IsNullOrEmpty(context) ? stored : context;
        }

        public static string GetOwnerId(object timer)
        {
            try
            {
                IDictionary d = Providers(timer);
                if (d != null && d.Contains("OwnerUserId"))
                    return d["OwnerUserId"] as string;
            }
            catch (Exception)
            {
            }
            return null;
        }

        /// <summary>Copia el dueño de 'series' a 'timer' (para los timers que nacen de una serie).</summary>
        public static void CopyOwner(object timer, object series)
        {
            try
            {
                string o = GetOwnerId(series);
                if (o != null)
                {
                    IDictionary d = Providers(timer);
                    if (d != null)
                        d["OwnerUserId"] = o;
                }
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Raíz de grabación por usuario: «&lt;root&gt;/&lt;owner&gt;», creando la carpeta. Si el timer no tiene
        /// dueño o root es nulo, devuelve root sin tocar. owner = nombre de usuario (ProviderIds["OwnerUserId"]).</summary>
        public static string UserBase(string root, object timer)
        {
            string owner = GetOwnerId(timer);
            Trace("UserBase", "root=" + (root ?? "null") + " user=" + (owner ?? "null"));
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(owner))
                return root;
            try
            {
                RememberRoot(root);   // apunta la raíz para que el motor de items aísle la navegación
                string dir = SafeUnderRoot(root, FolderName(owner));
                if (dir == null)
                {
                    Trace("UserBase", "nombre no seguro, uso la raiz comun");
                    return root;   // nombre no seguro: cae a la raíz común, no inventa rutas raras
                }
                if (!Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                return dir;
            }
            catch (Exception e)
            {
                Trace("UserBase", "excepcion: " + e.Message);
                return root;
            }
        }

        /// <summary>Nombre de carpeta válido a partir del nombre de usuario. Reemplaza por '_' los caracteres inválidos
        /// y SIEMPRE los separadores '/' y '\' (aunque el SO no los marque inválidos), y colapsa «.»/«..» a «_».</summary>
        static string SafeName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "_";
            char[] bad = Path.GetInvalidFileNameChars();
            var sb = new System.Text.StringBuilder(name.Length);
            foreach (char c in name)
            {
                bool ok = c != '/' && c != '\\';
                for (int i = 0; ok && i < bad.Length; i++)
                    if (bad[i] == c) ok = false;
                sb.Append(ok ? c : '_');
            }
            string s = sb.ToString().Trim().TrimEnd('.');
            return s.Length == 0 ? "_" : s;
        }

        /// <summary>Nombre DEFINITIVO de la carpeta del usuario. Para un nombre normal (el saneado coincide con el
        /// original) es el propio nombre: la carpeta sigue siendo «por nombre» y legible. Solo si al sanear cambia algo
        /// (caracteres raros, «.»/«..», espacios/puntos al borde) se añade un sufijo determinista del nombre ORIGINAL,
        /// para que dos nombres distintos que se sanean igual (p.ej. «..» y «_», o «../x» y «.._x») NO compartan carpeta.
        /// Es determinista entre procesos, así que creación, borrado y filtros calculan siempre la misma carpeta.</summary>
        static string FolderName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "_";
            string safe = SafeName(name);
            if (string.Equals(safe, name, StringComparison.Ordinal))
                return safe;                       // nombre normal: carpeta = nombre tal cual
            return safe + "~" + ShortHash(name);   // nombre saneado: desambiguar con el original
        }

        /// <summary>Hash FNV-1a de 32 bits en hex (8 dígitos), determinista entre procesos (no usa string.GetHashCode,
        /// que está aleatorizado). Sirve de sufijo para desambiguar carpetas de nombres «raros».</summary>
        static string ShortHash(string s)
        {
            uint h = 2166136261u;
            if (s != null)
                foreach (char c in s)
                {
                    h = (h ^ (byte)(c & 0xFF)) * 16777619u;
                    h = (h ^ (byte)((c >> 8) & 0xFF)) * 16777619u;
                }
            return h.ToString("x8");
        }

        /// <summary>Devuelve «&lt;root&gt;/&lt;name&gt;» SOLO si es seguro para crear/borrar: nombre no vacío ni «.»/«..», sin
        /// separadores, y la ruta resuelta queda EXACTAMENTE un nivel dentro de root (su carpeta padre ES la raíz). Si
        /// no, null y no se toca nada. Blindaje contra el borrado recursivo (un usuario «..» no puede salir de la raíz).</summary>
        static string SafeUnderRoot(string root, string name)
        {
            try
            {
                if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(name))
                    return null;
                if (name == "." || name == ".." || name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0)
                    return null;
                if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    return null;
                string rootFull = Path.GetFullPath(root).TrimEnd('/', '\\');
                string dir = Path.GetFullPath(Path.Combine(rootFull, name));
                string parent = Path.GetDirectoryName(dir);
                if (parent == null)
                    return null;
                if (!string.Equals(parent.TrimEnd('/', '\\'), rootFull, StringComparison.Ordinal))
                    return null;   // no está exactamente un nivel bajo la raíz
                if (string.Equals(dir.TrimEnd('/', '\\'), rootFull, StringComparison.Ordinal))
                    return null;   // es la propia raíz
                return dir;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Si 'actor' (el usuario que pide la acción) no es el dueño del timer, lanza excepción. Si el timer
        /// no tiene dueño (grabaciones antiguas) o no hay actor (acción interna de Emby, no de una persona), deja pasar.</summary>
        public static void AssertOwner(object timer, string actor)
        {
            if (actor == null || timer == null)
                return;
            string owner = GetOwnerId(timer);
            if (owner != null && !string.Equals(owner, actor, StringComparison.Ordinal))
                throw new InvalidOperationException("Esta grabacion es de otro usuario.");
        }

        /// <summary>Al editar un timer: comprueba que 'actor' es el dueño del timer existente (si no, lanza), y
        /// conserva el dueño en el timer actualizado (el DTO que llega de la app no trae el dueño y se perdería al
        /// reconstruir el timer). 'existing' puede ser null (timer no encontrado): no hace nada.</summary>
        public static void UpdateGuard(object existing, object updated, string actor)
        {
            if (existing == null)
                return;
            AssertOwner(existing, actor);
            string owner = GetOwnerId(existing);
            if (owner != null)
            {
                try
                {
                    IDictionary d = Providers(updated);
                    if (d != null)
                        d["OwnerUserId"] = owner;
                }
                catch (Exception)
                {
                }
            }
        }

        static object Policy(object user)
        {
            if (user == null)
                return null;
            PropertyInfo p = user.GetType().GetProperty("Policy");
            return p != null ? p.GetValue(user) : null;
        }

        /// <summary>Límite de reproducciones simultáneas del usuario (UserPolicy.SimultaneousStreamLimit). 0 = ilimitado.</summary>
        public static int SimultaneousLimit(object user)
        {
            try
            {
                object p = Policy(user);
                if (p == null)
                    return 0;
                PropertyInfo lim = p.GetType().GetProperty("SimultaneousStreamLimit");
                object v = lim != null ? lim.GetValue(p) : null;
                return v is int ? (int)v : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        static DateTimeOffset ReadDate(object o, string prop)
        {
            try
            {
                PropertyInfo p = o.GetType().GetProperty(prop);
                object v = p != null ? p.GetValue(o) : null;
                return v is DateTimeOffset ? (DateTimeOffset)v : DateTimeOffset.MinValue;
            }
            catch (Exception)
            {
                return DateTimeOffset.MinValue;
            }
        }

        static int ReadInt(object o, string prop)
        {
            try
            {
                PropertyInfo p = o.GetType().GetProperty(prop);
                object v = p != null ? p.GetValue(o) : null;
                return v is int ? (int)v : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        static string ReadStr(object o, string prop)
        {
            try
            {
                PropertyInfo p = o.GetType().GetProperty(prop);
                object v = p != null ? p.GetValue(o) : null;
                return v != null ? v.ToString() : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Ventana del timer con sus márgenes: [inicio - prePadding, fin + postPadding].</summary>
        static bool Window(object timer, out DateTimeOffset start, out DateTimeOffset end)
        {
            start = ReadDate(timer, "StartDate");
            end = ReadDate(timer, "EndDate");
            if (start == DateTimeOffset.MinValue || end == DateTimeOffset.MinValue || end <= start)
                return false;
            start = start.AddSeconds(-ReadInt(timer, "PrePaddingSeconds"));
            end = end.AddSeconds(ReadInt(timer, "PostPaddingSeconds"));
            return true;
        }

        /// <summary>Límite de grabaciones a la vez: si el dueño del timer nuevo ya tiene 'limit' grabaciones que
        /// solapan en el tiempo con esta, lanza una excepción (la app muestra el error y no se programa). 'existing'
        /// son todos los timers actuales. limit 0 o negativo = sin límite.</summary>
        public static void CheckLimit(IEnumerable existing, object newTimer, string owner, int limit)
        {
            if (limit <= 0 || newTimer == null || existing == null || owner == null)
                return;
            DateTimeOffset ns, ne;
            if (!Window(newTimer, out ns, out ne))
                return;
            string newId = ReadStr(newTimer, "Id");
            int count = 0;
            foreach (object t in existing)
            {
                if (t == null)
                    continue;
                string id = ReadStr(t, "Id");
                if (newId != null && string.Equals(id, newId, StringComparison.Ordinal))
                    continue;                                   // el propio timer, si ya estuviera en la lista
                if (!string.Equals(GetOwnerId(t), owner, StringComparison.Ordinal))
                    continue;                                   // de otro usuario
                DateTimeOffset s, e;
                if (!Window(t, out s, out e))
                    continue;
                if (ns < e && s < ne)                            // se solapan
                    count++;
            }
            if (count + 1 > limit)
                throw new InvalidOperationException(
                    "Has alcanzado tu limite de " + limit + " grabacion(es) a la vez. Cancela otra o espera a que termine para programar esta.");
        }

        public static bool IsAdmin(object user)
        {
            try
            {
                object p = Policy(user);
                if (p == null)
                    return false;
                PropertyInfo a = p.GetType().GetProperty("IsAdministrator");
                object v = a != null ? a.GetValue(p) : null;
                return v is bool && (bool)v;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Id del usuario que actúa, para ver/cancelar/editar; null si es administrador (null = ver y poder
        /// con todo, sin filtro ni candado). Así el admin gestiona el DVR de todos.</summary>
        public static string GetActorId(object user)
        {
            return IsAdmin(user) ? null : GetUserId(user);
        }

        static long ReadLong(object o, string prop)
        {
            try
            {
                PropertyInfo p = o.GetType().GetProperty(prop);
                object v = p != null ? p.GetValue(o) : null;
                return v is long l ? l : (v is int i ? i : 0L);
            }
            catch (Exception)
            {
                return 0L;
            }
        }

        static MethodInfo FindMethod(object obj, string name, int paramCount)
        {
            foreach (MethodInfo mi in obj.GetType().GetMethods())
                if (mi.Name == name && mi.GetParameters().Length == paramCount)
                    return mi;
            return null;
        }

        static bool UnderAnyRoot(string path, System.Collections.Generic.List<string> roots)
        {
            if (string.IsNullOrEmpty(path))
                return false;
            foreach (string root in roots)
                if (path == root || path.StartsWith(root + Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                    || path.StartsWith(root + "/", StringComparison.Ordinal))
                    return true;
            return false;
        }

        /// <summary>Automatiza el aislamiento de la biblioteca de grabaciones con «carpetas excluidas» (UserPolicy.
        /// ExcludedSubFolders), nativo de Emby: cada usuario normal excluye la carpeta de grabaciones de los DEMÁS; el
        /// administrador no excluye ninguna (ve todo). Conserva las exclusiones ajenas a las grabaciones. Solo escribe
        /// la política de un usuario si cambia. recordingFolders = BaseItem[] con las raíces de grabación.</summary>
        public static void SyncExclusions(object userManager, object recordingFolders)
        {
            try
            {
                if (userManager == null)
                    return;
                var roots = new System.Collections.Generic.List<string>();
                if (recordingFolders is Array rf)
                    foreach (object f in rf)
                    {
                        string p = ReadStr(f, "Path");
                        if (!string.IsNullOrEmpty(p))
                            roots.Add(p);
                    }
                if (roots.Count == 0)
                    return;
                PropertyInfo usersProp = userManager.GetType().GetProperty("Users");
                Array users = usersProp != null ? usersProp.GetValue(userManager) as Array : null;
                if (users == null)
                    return;
                var names = new System.Collections.Generic.List<string>();
                foreach (object u in users)
                {
                    string n = GetUserId(u);
                    if (!string.IsNullOrEmpty(n))
                        names.Add(SafeName(n));
                }
                MethodInfo getPolicy = FindMethod(userManager, "GetUserPolicy", 1);
                MethodInfo updatePolicy = FindMethod(userManager, "UpdateUserPolicy", 2);
                if (getPolicy == null || updatePolicy == null)
                    return;
                foreach (object u in users)
                {
                    string me = SafeName(GetUserId(u));
                    object policy = getPolicy.Invoke(userManager, new object[] { u });
                    if (policy == null)
                        continue;
                    PropertyInfo exProp = policy.GetType().GetProperty("ExcludedSubFolders");
                    if (exProp == null || exProp.PropertyType != typeof(string[]))
                        continue;
                    string[] current = exProp.GetValue(policy) as string[] ?? new string[0];
                    var keep = new System.Collections.Generic.List<string>();
                    foreach (string e in current)
                        if (!UnderAnyRoot(e, roots))
                            keep.Add(e);                       // conserva exclusiones que no son de grabaciones
                    if (!IsAdmin(u))
                        foreach (string root in roots)
                            foreach (string name in names)
                                if (name != me)
                                    keep.Add(Path.Combine(root, name));   // excluir la carpeta de los demás
                    string[] desired = keep.ToArray();
                    if (!SameSet(current, desired))
                    {
                        exProp.SetValue(policy, desired);
                        updatePolicy.Invoke(userManager, new object[] { ReadLong(u, "InternalId"), policy });
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Al borrar un usuario: borra su carpeta de grabaciones «&lt;raíz&gt;/&lt;usuario&gt;» y todo lo grabado, en
        /// cada raíz de grabación conocida (fichero de raíces que escribe el lado de TV en directo). Idempotente: si la
        /// carpeta no existe, no hace nada. No hay exclusiones que limpiar (ese enfoque se descartó).</summary>
        public static void OnUserDeleted(object userManager, object user)
        {
            try
            {
                if (user == null)
                    return;
                string owner = GetUserId(user);                 // nombre crudo (como se guarda el dueño en el timer)
                int cancelled = CancelUserTimers(userManager, owner);   // cancela sus timers/series antes de borrar
                if (cancelled > 0)
                {
                    // Si había grabaciones en curso, dar un respiro a Emby para que cierre la grabación (escribe .nfo en
                    // la carpeta) ANTES de borrarla, y no deje una excepción en el log por escribir en una carpeta ya
                    // borrada. Solo se espera cuando de verdad se canceló algo (el caso normal/inocuo no espera).
                    try { System.Threading.Thread.Sleep(2500); } catch (Exception) { }
                }
                string deleted = FolderName(owner);             // misma carpeta que al crear (coherente)
                if (string.IsNullOrEmpty(deleted))
                    return;
                string[] roots = ReadRoots();
                foreach (string root in roots)
                {
                    try
                    {
                        string dir = SafeUnderRoot(root, deleted);   // blindaje: solo un nivel dentro de la raíz
                        if (dir == null)
                        {
                            Trace("UserDeleted", "nombre no seguro para " + root + ", NO borro");
                            continue;
                        }
                        if (Directory.Exists(dir))
                        {
                            Trace("UserDeleted", "borro " + dir);
                            Directory.Delete(dir, true);
                        }
                    }
                    catch (Exception e)
                    {
                        Trace("UserDeleted", "no se pudo borrar en " + root + ": " + e.Message);
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Cancela todos los timers y series-timers cuyo dueño es 'owner' (el usuario que se borra), para que no
        /// sigan grabando a nombre de un usuario que ya no existe. Best-effort y TODO en try/catch: si algo del camino
        /// por reflexión falla, no cancela nada (comportamiento anterior) pero nunca rompe el borrado del usuario.
        /// Camino: UserManager -> IServerApplicationHost.Resolve&lt;ILiveTvManager&gt;() -> LiveTvManager._embyTvProvider
        /// (EmbyTV) -> GetTimers()/GetSeriesTimers() (internos, con dueño) -> ILiveTvManager.CancelTimer(id)/CancelSeriesTimer(id).</summary>
        static int CancelUserTimers(object userManager, string owner)
        {
            try
            {
                if (userManager == null || string.IsNullOrEmpty(owner))
                    return 0;
                object appHost = FieldByTypeName(userManager, "IServerApplicationHost");
                object ltm = ResolveService(appHost, "MediaBrowser.Controller.LiveTv.ILiveTvManager");
                if (ltm == null)
                    return 0;
                object embyTv = FieldByTypeName(ltm, "EmbyTV");
                if (embyTv == null)
                    return 0;
                int n = CancelMatching(ltm, embyTv, "GetTimers", "CancelTimer", owner);
                n += CancelMatching(ltm, embyTv, "GetSeriesTimers", "CancelSeriesTimer", owner);
                return n;
            }
            catch (Exception e)
            {
                Trace("UserDeleted", "CancelUserTimers excepcion: " + e.Message);
                return 0;
            }
        }

        /// <summary>Saca los timers de 'embyTv' con el getter indicado (GetTimers/GetSeriesTimers), recoge los Id de los
        /// que son de 'owner' y luego los cancela con el método indicado de 'ltm'. Recoge primero y cancela después
        /// (cancelar modifica la colección). Cada cancelación en su propio try.</summary>
        static int CancelMatching(object ltm, object embyTv, string getter, string canceller, string owner)
        {
            int done = 0;
            try
            {
                MethodInfo g = embyTv.GetType().GetMethod(getter, Type.EmptyTypes);
                object list = g != null ? g.Invoke(embyTv, null) : null;
                var ids = new System.Collections.Generic.List<string>();
                if (list is IEnumerable en)
                    foreach (object t in en)
                        if (string.Equals(GetOwnerId(t), owner, StringComparison.Ordinal))
                        {
                            string id = ReadStr(t, "Id");
                            if (!string.IsNullOrEmpty(id))
                                ids.Add(id);
                        }
                if (ids.Count == 0)
                    return 0;
                MethodInfo c = null;
                foreach (MethodInfo mi in ltm.GetType().GetMethods())
                    if (mi.Name == canceller && mi.GetParameters().Length == 1 && mi.GetParameters()[0].ParameterType.Name == "String")
                    { c = mi; break; }
                if (c == null)
                    return 0;
                foreach (string id in ids)
                    try
                    {
                        c.Invoke(ltm, new object[] { id });
                        done++;
                        Trace("UserDeleted", canceller + " " + id + " de " + owner);
                    }
                    catch (Exception)
                    {
                    }
            }
            catch (Exception)
            {
            }
            return done;
        }

        /// <summary>appHost.Resolve&lt;T&gt;() por reflexión, donde T es el tipo (interfaz) de nombre completo dado, buscado
        /// entre los ensamblados cargados. null si no se puede.</summary>
        static object ResolveService(object appHost, string typeFullName)
        {
            try
            {
                if (appHost == null)
                    return null;
                Type t = FindLoadedType(typeFullName);
                if (t == null)
                    return null;
                foreach (MethodInfo mi in appHost.GetType().GetMethods())
                    if (mi.Name == "Resolve" && mi.IsGenericMethodDefinition && mi.GetParameters().Length == 0)
                        return mi.MakeGenericMethod(t).Invoke(appHost, null);
            }
            catch (Exception)
            {
            }
            return null;
        }

        static Type FindLoadedType(string fullName)
        {
            try
            {
                foreach (System.Reflection.Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try
                    {
                        Type t = asm.GetType(fullName);
                        if (t != null)
                            return t;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return null;
        }

        /// <summary>Primer valor de campo de 'obj' (recorriendo la jerarquía) cuyo tipo se llama 'typeName'. null si no hay.</summary>
        static object FieldByTypeName(object obj, string typeName)
        {
            if (obj == null)
                return null;
            for (Type t = obj.GetType(); t != null; t = t.BaseType)
                foreach (FieldInfo fi in t.GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                    if (fi.FieldType.Name == typeName)
                    {
                        object v = fi.GetValue(obj);
                        if (v != null)
                            return v;
                    }
            return null;
        }

        static string LastSegment(string path)
        {
            if (string.IsNullOrEmpty(path))
                return path;
            string p = path.TrimEnd('/', '\\');
            int i = p.LastIndexOfAny(new char[] { '/', '\\' });
            return i >= 0 ? p.Substring(i + 1) : p;
        }

        // --- Aislamiento de la biblioteca navegada (motor de items, otra DLL) ---
        // Fichero compartido con las carpetas raíz de grabación: lo escribe el lado de TV en directo (al grabar o al
        // listar grabaciones) y lo lee el filtro del motor de items. Así el motor sabe qué rutas son de grabaciones.
        static string RootsFile()
        {
            return Path.Combine(Path.GetTempPath(), "emby-dvr-roots.txt");
        }

        /// <summary>Apunta una carpeta raíz de grabación en el fichero compartido (sin duplicar).</summary>
        public static void RememberRoot(string root)
        {
            if (string.IsNullOrEmpty(root))
                return;
            try
            {
                string f = RootsFile();
                var set = new System.Collections.Generic.List<string>(ReadRoots());
                if (set.Contains(root))
                    return;
                set.Add(root);
                File.WriteAllText(f, string.Join("\n", set.ToArray()));
            }
            catch (Exception)
            {
            }
        }

        static string[] ReadRoots()
        {
            try
            {
                string f = RootsFile();
                if (!File.Exists(f))
                    return new string[0];
                var list = new System.Collections.Generic.List<string>();
                foreach (string line in File.ReadAllLines(f))
                    if (!string.IsNullOrEmpty(line))
                        list.Add(line);
                return list.ToArray();
            }
            catch (Exception)
            {
                return new string[0];
            }
        }

        /// <summary>Primer segmento de 'path' justo DESPUÉS de 'root' (el nombre de la carpeta de usuario); null si
        /// 'path' no cuelga de 'root'.</summary>
        static string SegmentUnder(string path, string root)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root))
                return null;
            string r = root.TrimEnd('/', '\\');
            if (path.Length <= r.Length + 1)
                return null;
            if (!path.StartsWith(r, StringComparison.Ordinal))
                return null;
            char sep = path[r.Length];
            if (sep != '/' && sep != '\\')
                return null;
            string rest = path.Substring(r.Length + 1);
            int i = rest.IndexOfAny(new char[] { '/', '\\' });
            return i >= 0 ? rest.Substring(0, i) : rest;
        }

        /// <summary>Filtra el resultado de una consulta de items (navegación de biblioteca): oculta los items que están
        /// bajo «&lt;raíz de grabación&gt;/&lt;otro usuario&gt;». Solo actúa con un usuario no administrador; las consultas
        /// internas (sin usuario) o del admin no se tocan. Devuelve el mismo objeto.</summary>
        public static object FilterBrowse(object result, object user, object libraryManager)
        {
            try
            {
                if (result == null || user == null || IsAdmin(user))
                    return result;
                string viewer = FolderName(GetUserId(user));
                if (string.IsNullOrEmpty(viewer))
                    return result;
                string[] roots = ReadRoots();
                if (roots.Length == 0)
                    return result;
                PropertyInfo itemsProp = result.GetType().GetProperty("Items");
                Array items = itemsProp != null ? itemsProp.GetValue(result) as Array : null;
                if (items == null || items.Length == 0)
                    return result;
                Array filtered = FastFilter(items, roots, viewer);
                if (ReferenceEquals(filtered, items))
                    return result;                       // nada que ocultar: no se toca el resultado
                int removed = items.Length - filtered.Length;
                itemsProp.SetValue(result, filtered);
                PropertyInfo countProp = result.GetType().GetProperty("TotalRecordCount");
                if (countProp != null && countProp.CanWrite)
                {
                    object tc = countProp.GetValue(result);
                    if (tc is int n)
                        countProp.SetValue(result, n - removed < filtered.Length ? filtered.Length : n - removed);
                }
            }
            catch (Exception)
            {
            }
            return result;
        }

        /// <summary>true si 'path' cuelga de «&lt;alguna raíz&gt;/&lt;otro usuario&gt;» (hay que ocultarlo al viewer). Si no cuelga
        /// de ninguna raíz (biblioteca normal) o la ruta es nula, NO se oculta.</summary>
        static bool HiddenFromViewer(string path, string[] roots, string viewer)
        {
            if (string.IsNullOrEmpty(path))
                return false;
            foreach (string root in roots)
            {
                string seg = SegmentUnder(path, root);
                if (seg != null && !string.Equals(seg, viewer, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        /// <summary>Filtra un array de items de forma BARATA (crítico para producción: se ejecuta en CADA consulta de
        /// usuario sobre bibliotecas enormes). Claves de rendimiento: (1) resuelve la propiedad «Path» por reflexión UNA
        /// sola vez (no por ítem); (2) NUNCA pide el ítem a la base de datos por ruta nula (eso es lo que disparaba el
        /// coste: GetItemById por ítem) — un ítem sin ruta se trata como «no es grabación» y se deja; (3) primera pasada
        /// solo para ver si hay ALGO que ocultar: si no, devuelve el MISMO array sin asignar nada (el caso normal, una
        /// biblioteca sin grabaciones de otros). Solo construye un array nuevo cuando de verdad se oculta algo.</summary>
        static Array FastFilter(Array items, string[] roots, string viewer)
        {
            if (items == null || items.Length == 0)
                return items;
            Type et = items.GetType().GetElementType();
            PropertyInfo pathProp = et != null ? et.GetProperty("Path") : null;
            int firstHidden = -1;
            for (int i = 0; i < items.Length; i++)
                if (HiddenFast(items.GetValue(i), pathProp, roots, viewer)) { firstHidden = i; break; }
            if (firstHidden < 0)
                return items;                            // nada que ocultar: mismo array, cero asignaciones
            var kept = new System.Collections.Generic.List<object>(items.Length);
            for (int i = 0; i < firstHidden; i++)
                kept.Add(items.GetValue(i));
            for (int i = firstHidden + 1; i < items.Length; i++)
            {
                object it = items.GetValue(i);
                if (!HiddenFast(it, pathProp, roots, viewer))
                    kept.Add(it);
            }
            Array dst = Array.CreateInstance(et ?? typeof(object), kept.Count);
            for (int i = 0; i < kept.Count; i++)
                dst.SetValue(kept[i], i);
            return dst;
        }

        /// <summary>¿Hay que ocultar este ítem al viewer? Lee la ruta con la PropertyInfo ya resuelta (sin GetProperty
        /// por ítem y sin tocar la BD). Ruta nula -> no se oculta.</summary>
        static bool HiddenFast(object item, PropertyInfo pathProp, string[] roots, string viewer)
        {
            try
            {
                string path = pathProp != null ? pathProp.GetValue(item) as string : ReadStr(item, "Path");
                return HiddenFromViewer(path, roots, viewer);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Busca GetItemById(Int64) en 'manager'; si no lo tiene, en su campo ILibraryManager. Deja en 'target'
        /// el objeto sobre el que invocarlo (el propio manager o su ILibraryManager). null si no hay.</summary>
        static MethodInfo FindGetById(object manager, out object target)
        {
            target = manager;
            if (manager == null)
                return null;
            foreach (MethodInfo mi in manager.GetType().GetMethods())
                if (mi.Name == "GetItemById" && mi.GetParameters().Length == 1 && mi.GetParameters()[0].ParameterType.Name == "Int64")
                    return mi;
            foreach (FieldInfo fi in manager.GetType().GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance))
                if (fi.FieldType.Name == "ILibraryManager")
                {
                    object lm = fi.GetValue(manager);
                    if (lm != null)
                    {
                        target = lm;
                        foreach (MethodInfo mi in lm.GetType().GetMethods())
                            if (mi.Name == "GetItemById" && mi.GetParameters().Length == 1 && mi.GetParameters()[0].ParameterType.Name == "Int64")
                                return mi;
                    }
                }
            return null;
        }

        /// <summary>Resuelve el objeto User a partir de un UserId (Int64) usando el IUserManager que tenga 'manager'
        /// dentro. null si no se puede.</summary>
        static object UserFromId(object manager, long userId)
        {
            try
            {
                if (manager == null || userId == 0)
                    return null;
                foreach (FieldInfo fi in manager.GetType().GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance))
                    if (fi.FieldType.Name == "IUserManager")
                    {
                        object um = fi.GetValue(manager);
                        if (um == null)
                            return null;
                        foreach (MethodInfo mi in um.GetType().GetMethods())
                            if (mi.Name == "GetUserById" && mi.GetParameters().Length == 1 && mi.GetParameters()[0].ParameterType.Name == "Int64")
                                return mi.Invoke(um, new object[] { userId });
                    }
            }
            catch (Exception)
            {
            }
            return null;
        }

        /// <summary>Filtra el array de items de «Últimos añadidos» (/Items/Latest, GetLatestItems devuelve BaseItem[]):
        /// oculta los que están bajo «&lt;raíz&gt;/&lt;otro usuario&gt;». Como la consulta solo trae UserId (Int64), el User se
        /// resuelve con el IUserManager del gestor. Admin, usuario nulo o sin raíces -> no toca. Devuelve el array (el
        /// mismo si no cambia nada, o uno nuevo filtrado del mismo tipo de elemento).</summary>
        public static object FilterLatest(object items, long userId, object manager)
        {
            try
            {
                if (!(items is Array arr) || arr.Length == 0)
                    return items;
                object user = UserFromId(manager, userId);
                if (user == null || IsAdmin(user))
                    return items;
                string viewer = FolderName(GetUserId(user));
                if (string.IsNullOrEmpty(viewer))
                    return items;
                string[] roots = ReadRoots();
                if (roots.Length == 0)
                    return items;
                return FastFilter(arr, roots, viewer);
            }
            catch (Exception)
            {
            }
            return items;
        }

        /// <summary>Ruta de disco del item; si viene nula (item ligero), resuelve el item completo por InternalId.</summary>
        static string ItemPath(object item, object libMgr, MethodInfo getById)
        {
            string p = ReadStr(item, "Path");
            if (!string.IsNullOrEmpty(p) || libMgr == null || getById == null)
                return p;
            try
            {
                long id = ReadLong(item, "InternalId");
                if (id == 0)
                    return p;
                object full = getById.Invoke(libMgr, new object[] { id });
                return full != null ? ReadStr(full, "Path") : p;
            }
            catch (Exception)
            {
                return p;
            }
        }

        static bool SameSet(string[] a, string[] b)
        {
            if (a.Length != b.Length)
                return false;
            var set = new System.Collections.Generic.List<string>(a);
            foreach (string x in b)
                if (!set.Remove(x))
                    return false;
            return set.Count == 0;
        }

        /// <summary>Filtra un QueryResult de grabaciones ya hechas (BaseItem con Path) para dejar solo las del usuario:
        /// las que están bajo su carpeta «&lt;raíz&gt;/&lt;usuario&gt;». Las raíces se sacan de manager.GetRecordingFolders(user).
        /// user admin o sin nombre, o si no se pueden leer las raíces -> no filtra. Devuelve el mismo objeto.</summary>
        public static object FilterRecordings(object result, object user, object manager)
        {
            try
            {
                if (result == null || user == null || IsAdmin(user))
                    return result;
                string viewer = GetUserId(user);
                if (string.IsNullOrEmpty(viewer))
                    return result;
                string safe = FolderName(viewer);
                var prefixes = new System.Collections.Generic.List<string>();
                MethodInfo gf = null;
                foreach (MethodInfo mi in manager.GetType().GetMethods())
                    if (mi.Name == "GetRecordingFolders" && mi.GetParameters().Length == 2) { gf = mi; break; }
                if (gf != null)
                {
                    object fo = gf.Invoke(manager, new object[] { user, default(System.Threading.CancellationToken) });
                    if (fo is Array arr)
                        foreach (object folder in arr)
                        {
                            string rp = ReadStr(folder, "Path");
                            if (!string.IsNullOrEmpty(rp))
                            {
                                RememberRoot(rp);   // apunta la raíz para el aislamiento de navegación
                                prefixes.Add(Path.Combine(rp, safe));
                            }
                        }
                }
                if (prefixes.Count == 0)
                {
                    Trace("Recordings", "viewer=" + viewer + " SIN raices -> no filtro");
                    return result;
                }
                PropertyInfo itemsProp = result.GetType().GetProperty("Items");
                Array items = itemsProp != null ? itemsProp.GetValue(result) as Array : null;
                if (items == null)
                    return result;
                // Tras un refresco de biblioteca, los items pueden venir «ligeros» sin Path; se resuelve el item completo
                // por su InternalId con el ILibraryManager que ya tiene el LiveTvManager.
                object libMgr = null;
                MethodInfo getById = null;
                foreach (FieldInfo fi in manager.GetType().GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance))
                    if (fi.FieldType.Name == "ILibraryManager") { libMgr = fi.GetValue(manager); break; }
                if (libMgr != null)
                    foreach (MethodInfo mi in libMgr.GetType().GetMethods())
                        if (mi.Name == "GetItemById" && mi.GetParameters().Length == 1 && mi.GetParameters()[0].ParameterType.Name == "Int64")
                        { getById = mi; break; }
                string firstPath = items.Length > 0 ? ItemPath(items.GetValue(0), libMgr, getById) : "(lista vacia)";
                Trace("Recordings", "viewer=" + viewer + " prefijos=[" + string.Join(" | ", prefixes.ToArray()) + "] total=" + items.Length + " ej.ruta=" + (firstPath ?? "null"));
                var kept = new System.Collections.Generic.List<object>();
                for (int i = 0; i < items.Length; i++)
                {
                    object it = items.GetValue(i);
                    string p = ItemPath(it, libMgr, getById);
                    bool mine = false;
                    if (!string.IsNullOrEmpty(p))
                        foreach (string pre in prefixes)
                            if (p == pre || p.StartsWith(pre + Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                                || p.StartsWith(pre + "/", StringComparison.Ordinal)) { mine = true; break; }
                    if (mine)
                        kept.Add(it);
                }
                if (kept.Count == items.Length)
                    return result;
                Array dst = Array.CreateInstance(items.GetType().GetElementType(), kept.Count);
                for (int i = 0; i < kept.Count; i++)
                    dst.SetValue(kept[i], i);
                itemsProp.SetValue(result, dst);
                PropertyInfo countProp = result.GetType().GetProperty("TotalRecordCount");
                if (countProp != null && countProp.CanWrite)
                    countProp.SetValue(result, kept.Count);
            }
            catch (Exception)
            {
            }
            return result;
        }

        /// <summary>Quita de una lista (IList de timers) los que NO son del viewer (deja los suyos y los sin dueño).
        /// Si viewer es null (admin o acción interna) no toca nada. Modifica la lista en el sitio.</summary>
        public static void RemoveNotOwned(object list, string viewer)
        {
            if (viewer == null || !(list is IList l))
                return;
            try
            {
                for (int i = l.Count - 1; i >= 0; i--)
                {
                    string owner = GetOwnerId(l[i]);
                    if (owner != null && !string.Equals(owner, viewer, StringComparison.Ordinal))
                        l.RemoveAt(i);
                }
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Filtra un QueryResult de timers para dejar solo los del actor (y los sin dueño, grabaciones
        /// antiguas). Si actor es null (administrador o acción interna), no cambia nada. Devuelve el mismo objeto.</summary>
        public static object FilterTimers(object queryResult, string actor)
        {
            if (queryResult == null || actor == null)
                return queryResult;
            try
            {
                PropertyInfo itemsProp = queryResult.GetType().GetProperty("Items");
                Array items = itemsProp != null ? itemsProp.GetValue(queryResult) as Array : null;
                if (items == null)
                    return queryResult;
                Type element = items.GetType().GetElementType();
                int kept = 0;
                for (int i = 0; i < items.Length; i++)
                {
                    object t = items.GetValue(i);
                    string owner = GetOwnerId(t);
                    if (owner == null || string.Equals(owner, actor, StringComparison.Ordinal))
                        kept++;
                }
                if (kept == items.Length)
                    return queryResult;
                Array dst = Array.CreateInstance(element, kept);
                int j = 0;
                for (int i = 0; i < items.Length; i++)
                {
                    object t = items.GetValue(i);
                    string owner = GetOwnerId(t);
                    if (owner == null || string.Equals(owner, actor, StringComparison.Ordinal))
                        dst.SetValue(t, j++);
                }
                itemsProp.SetValue(queryResult, dst);
                PropertyInfo countProp = queryResult.GetType().GetProperty("TotalRecordCount");
                if (countProp != null && countProp.CanWrite)
                    countProp.SetValue(queryResult, kept);
            }
            catch (Exception)
            {
            }
            return queryResult;
        }
    }
}
