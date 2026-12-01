cmake_minimum_required(VERSION 3.16)
project(rtl_fixture C)
add_library(rtl_fixture SHARED rtl_fixture.c)
set_target_properties(rtl_fixture PROPERTIES WINDOWS_EXPORT_ALL_SYMBOLS ON)
