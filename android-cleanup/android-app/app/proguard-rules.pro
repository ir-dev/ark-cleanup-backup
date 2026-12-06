# R8 rules for the release build. The app's own code needs none: everything it loads by name is
# referenced from the manifest (activity, provider, MoveJobService, WorkManager's workers by class).
# What follows is for the libraries behind Move to a drive (net/).

# smbj sends its events through mbassador, which finds the receiving methods by their @Handler
# annotation at run time: keep those methods, the annotations, and mbassador itself (small).
-keepattributes RuntimeVisibleAnnotations,RuntimeVisibleParameterAnnotations,AnnotationDefault,Signature,InnerClasses,EnclosingMethod
-keep class net.engio.mbassy.** { *; }
-keepclassmembers class * {
    @net.engio.mbassy.listener.Handler <methods>;
}

# Classes the libraries name but Android does not have (from R8's missing_rules.txt, each checked):
# - javax.el: mbassador's expression filters (@Handler(condition = ...)), which smbj never uses.
# - org.ietf.jgss: smbj's Kerberos login, offered only where javax.security.auth.kerberos exists (not on Android);
#   ARK Cleanup signs in with a user name and password (NTLM) or as a guest.
# - java.rmi.UnmarshalException: dcerpc throws it on a malformed reply. On Android that surfaces as
#   NoClassDefFoundError, which the share listing catches (ui/MoveSheet.kt) and then asks for the folder's name.
-dontwarn javax.el.**
-dontwarn org.ietf.jgss.**
-dontwarn java.rmi.UnmarshalException
