/* Duplicate contacts: a pure function over what the phone's contact list holds.
 * A port of findDuplicateContacts in pwa-app/app/js/care.js. Read-only: ARK Cleanup never changes a contact.
 */
package co.immanuel.arkcleanup.core

class Contact(val name: String, val tels: List<String>, val emails: List<String>)
class ContactGroup(val reason: String, val members: List<Contact>)
class ContactReport(val checked: Int, val groups: List<ContactGroup>)

private fun phoneKey(raw: String): String {
    val digits = raw.filter { it in '0'..'9' }
    if (digits.length < 7) return ""
    return if (digits.length > 10) digits.takeLast(10) else digits   // ignore the country code and a leading 0
}
private fun emailKey(raw: String) = raw.trim().lowercase()
private fun nameKey(raw: String) = raw.trim().lowercase().replace(Regex("\\s+"), " ")

/**
 * Two contacts belong together when they share a phone number or an email address. Contacts that
 * only share a name are listed separately, because two people can have the same name.
 */
fun findDuplicateContacts(contacts: List<Contact>): ContactReport {
    val list = contacts.map { c ->
        Contact(c.name.trim(), c.tels.map { it.trim() }.filter { it.isNotEmpty() }.distinct(), c.emails.map(::emailKey).filter { it.isNotEmpty() }.distinct())
    }
    val parent = IntArray(list.size) { it }
    fun find(x0: Int): Int { var x = x0; while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x] }; return x }
    fun union(a: Int, b: Int) { val ra = find(a); val rb = find(b); if (ra != rb) parent[maxOf(ra, rb)] = minOf(ra, rb) }

    val seen = HashMap<String, Int>()
    for ((i, c) in list.withIndex()) {
        val keys = c.tels.map { val k = phoneKey(it); if (k.isNotEmpty()) "t:$k" else "" } + c.emails.map { "e:$it" }
        for (k in keys) { if (k.isEmpty()) continue; val prev = seen[k]; if (prev != null) union(prev, i) else seen[k] = i }
    }
    val byRoot = LinkedHashMap<Int, MutableList<Int>>()
    for (i in list.indices) byRoot.getOrPut(find(i)) { ArrayList() }.add(i)

    fun show(i: Int) = Contact(list[i].name.ifEmpty { "(no name)" }, list[i].tels, list[i].emails)
    val groups = ArrayList<ContactGroup>()
    for (members in byRoot.values) if (members.size > 1) groups.add(ContactGroup("Same number or email", members.map(::show)))

    val byName = LinkedHashMap<String, MutableList<Int>>()
    for (i in list.indices) { val k = nameKey(list[i].name); if (k.isEmpty()) continue; byName.getOrPut(k) { ArrayList() }.add(i) }
    for (members in byName.values) {
        if (members.size > 1 && members.map(::find).toSet().size > 1) groups.add(ContactGroup("Same name, different details", members.map(::show)))
    }
    // "Same number or email" first, then by the first member's name. A stable sort, like the web app's.
    val sorted = groups.sortedWith { a, b ->
        val c = b.reason.compareTo(a.reason)
        if (c != 0) c else if (a.members[0].name.lowercase() < b.members[0].name.lowercase()) -1 else 1
    }
    return ContactReport(list.size, sorted)
}

/** Show a number without putting all of it on screen. */
fun maskNumber(tel: String): String {
    val digits = tel.filter { it in '0'..'9' }
    return if (digits.length <= 4) tel else "•••• " + digits.takeLast(4)
}
