# Built by packaging/package-linux.sh, which passes version_ and staging (the finished file tree).
Name:           removexa
Version:        %{version_}
Release:        1
Summary:        Remove applications cleanly and stay in control
License:        MIT
URL:            https://github.com/IgorBabayan/removexa
ExclusiveArch:  x86_64
# Found by the library scan of rpmbuild: libc and libfontconfig. Loaded at run time, named by their libraries because
# Fedora and openSUSE call the packages differently:
Requires:       libX11.so.6()(64bit)
Requires:       libICE.so.6()(64bit)
Requires:       libSM.so.6()(64bit)
Requires:       libssl.so.3()(64bit)
Requires:       polkit
Recommends:     libGL.so.1()(64bit)
Recommends:     (snapper or timeshift)

# The programs are stripped and built already.
%global debug_package %{nil}
%global __strip /bin/true

%description
Uninstalls applications with the package manager that installed them, creates a verified recovery point first, and
shows what stayed behind. Everything that is cleaned up can be restored from quarantine.

%install
cp -a %{staging}/. %{buildroot}/

%files
/usr/bin/removexa
%dir /usr/lib/removexa
/usr/lib/removexa/removexa
/usr/lib/removexa/removexa-helper
/usr/lib/removexa/libSkiaSharp.so
/usr/lib/removexa/libHarfBuzzSharp.so
/usr/lib/removexa/libe_sqlite3.so
/usr/share/polkit-1/actions/io.github.igorbabayan.removexa.policy
/usr/share/applications/io.github.igorbabayan.removexa.desktop
/usr/share/metainfo/io.github.igorbabayan.removexa.metainfo.xml
/usr/share/icons/hicolor/256x256/apps/io.github.igorbabayan.removexa.png
/usr/share/icons/hicolor/scalable/apps/io.github.igorbabayan.removexa.svg
%license /usr/share/licenses/removexa/LICENSE
